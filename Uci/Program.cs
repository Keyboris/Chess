using System;
using System.Linq;
using Chess;

namespace Chess.Uci
{
    // Minimal UCI front end: https://www.wbec-ridderkerk.nl/html/UCIProtocol.html
    //
    // Extra (non-UCI) commands for development:
    //   d                    print the board, FEN and hash
    //   go perft <depth>     perft divide from the current position
    //   perftsuite [nodes]   run the standard perft suite (entries up to [nodes] leaf nodes, default 5M)
    //   eval                 static evaluation (White's point of view)
    //
    // Any command-line arguments are executed as a single command, then the program exits,
    // e.g. `chess-uci perftsuite 200000000`.
    public static class Program
    {
        private static Board _board = new();
        private static readonly Agent _agent = new();

        public static int Main(string[] args)
        {
            _board.Reset();

            if (args.Length > 0)
                return Execute(string.Join(' ', args)) ? 0 : 1;

            string? line;
            while ((line = Console.ReadLine()) != null)
            {
                line = line.Trim();
                if (line == "quit") break;
                if (line.Length == 0) continue;
                try
                {
                    Execute(line);
                }
                catch (Exception e)
                {
                    Console.WriteLine($"info string error: {e.Message}");
                }
            }
            return 0;
        }

        // Returns false only for a failed perft suite (used for the process exit code)
        private static bool Execute(string line)
        {
            string[] tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            switch (tokens[0])
            {
                case "uci":
                    Console.WriteLine("id name Chess");
                    Console.WriteLine("id author Keyboris");
                    Console.WriteLine("uciok");
                    break;
                case "isready":
                    Console.WriteLine("readyok");
                    break;
                case "ucinewgame":
                    _board.Reset();
                    _agent.ClearTT();
                    break;
                case "position":
                    HandlePosition(tokens);
                    break;
                case "go":
                    HandleGo(tokens);
                    break;
                case "stop":
                    // Search is synchronous, so by the time "stop" is read there is nothing to stop
                    break;
                case "d":
                    Console.WriteLine(_board);
                    break;
                case "eval":
                    Console.WriteLine($"Static eval (White POV): {Agent.Evaluate(_board)} cp");
                    break;
                case "perftsuite":
                    long maxNodes = tokens.Length > 1 ? long.Parse(tokens[1]) : 5_000_000;
                    return Perft.RunSuite(maxNodes, Console.WriteLine);
                default:
                    Console.WriteLine($"info string unknown command: {line}");
                    break;
            }
            return true;
        }

        // position [startpos | fen <fen>] [moves <m1> <m2> ...]
        private static void HandlePosition(string[] tokens)
        {
            int movesIdx = Array.IndexOf(tokens, "moves");
            int fenEnd = movesIdx >= 0 ? movesIdx : tokens.Length;

            var board = new Board();
            if (tokens.Length > 1 && tokens[1] == "startpos")
                board.Reset();
            else if (tokens.Length > 2 && tokens[1] == "fen")
                board.SetFen(string.Join(' ', tokens[2..fenEnd]));
            else
                throw new FormatException("expected 'position startpos' or 'position fen <fen>'");

            if (movesIdx >= 0)
            {
                foreach (string uci in tokens.Skip(movesIdx + 1))
                {
                    var move = MoveGen.ParseUciMove(board, uci)
                               ?? throw new FormatException($"illegal move '{uci}' in position {board.ToFen()}");
                    MoveGen.MakeMove(board, move);
                }
            }
            _board = board;
        }

        // go [perft <d>] [depth <d>] — time controls are accepted but ignored for now
        // (fixed depth until iterative deepening and time management exist)
        private static void HandleGo(string[] tokens)
        {
            int depth = _agent.DefaultDepth;
            for (int i = 1; i < tokens.Length - 1; i++)
            {
                if (tokens[i] == "perft")
                {
                    Perft.Divide(_board, int.Parse(tokens[i + 1]), Console.WriteLine);
                    return;
                }
                if (tokens[i] == "depth")
                    depth = int.Parse(tokens[i + 1]);
            }

            var result = _agent.Search(_board, depth);
            string score = Agent.IsMateScore(result.Score)
                ? $"mate {Agent.MateInMoves(result.Score)}"
                : $"cp {result.Score}";
            long nps = result.TimeMs > 0 ? result.Nodes * 1000 / result.TimeMs : 0;
            Console.WriteLine($"info depth {result.Depth} score {score} nodes {result.Nodes} nps {nps} time {result.TimeMs} pv {result.BestMove.ToUci()}");
            Console.WriteLine($"bestmove {result.BestMove.ToUci()}");
        }
    }
}
