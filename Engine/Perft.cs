using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Chess
{
    // Perft: counts leaf nodes of the legal move tree to a fixed depth.
    // Comparing against known-correct counts is the standard way to verify move generation.
    public static class Perft
    {
        public static long Run(Board board, int depth)
        {
            if (depth <= 0) return 1;
            var moves = MoveGen.GenerateLegalMoves(board);
            if (depth == 1) return moves.Count; // bulk counting

            long nodes = 0;
            foreach (var move in moves)
            {
                var undo = MoveGen.MakeMove(board, move);
                nodes += Run(board, depth - 1);
                MoveGen.UnmakeMove(board, undo);
            }
            return nodes;
        }

        // Prints the node count below each root move (same format as Stockfish's "go perft"),
        // which makes it easy to diff against a reference engine when hunting a bug.
        public static long Divide(Board board, int depth, Action<string> output)
        {
            var sw = Stopwatch.StartNew();
            long total = 0;
            foreach (var move in MoveGen.GenerateLegalMoves(board))
            {
                var undo = MoveGen.MakeMove(board, move);
                long n = Run(board, depth - 1);
                MoveGen.UnmakeMove(board, undo);
                output($"{move.ToUci()}: {n}");
                total += n;
            }
            sw.Stop();
            output("");
            output($"Nodes searched: {total}");
            output($"Time: {sw.ElapsedMilliseconds} ms, {Nps(total, sw)} nps");
            return total;
        }

        // Standard positions from https://www.chessprogramming.org/Perft_Results
        public static readonly (string Name, string Fen, long[] Counts)[] Suite =
        {
            ("startpos", Board.StartFen,
                new long[] { 20, 400, 8_902, 197_281, 4_865_609, 119_060_324 }),
            ("kiwipete", "r3k2r/p1ppqpb1/bn2pnp1/3PN3/1p2P3/2N2Q1p/PPPBBPPP/R3K2R w KQkq - 0 1",
                new long[] { 48, 2_039, 97_862, 4_085_603, 193_690_690 }),
            ("position 3", "8/2p5/3p4/KP5r/1R3p1k/8/4P1P1/8 w - - 0 1",
                new long[] { 14, 191, 2_812, 43_238, 674_624, 11_030_083 }),
            ("position 4", "r3k2r/Pppp1ppp/1b3nbN/nP6/BBP1P3/q4N2/Pp1P2PP/R2Q1RK1 w kq - 0 1",
                new long[] { 6, 264, 9_467, 422_333, 15_833_292 }),
            ("position 4 mirrored", "r2q1rk1/pP1p2pp/Q4n2/bbp1p3/Np6/1B3NBn/pPPP1PPP/R3K2R b KQ - 0 1",
                new long[] { 6, 264, 9_467, 422_333, 15_833_292 }),
            ("position 5", "rnbq1k1r/pp1Pbppp/2p5/8/2B5/8/PPP1NnPP/RNBQK2R w KQ - 1 8",
                new long[] { 44, 1_486, 62_379, 2_103_487, 89_941_194 }),
            ("position 6", "r4rk1/1pp1qppp/p1np1n2/2b1p1B1/2B1P1b1/P1NP1N2/1PP1QPPP/R4RK1 w - - 0 10",
                new long[] { 46, 2_079, 89_890, 3_894_594, 164_075_551 }),
        };

        // Runs every suite entry whose expected node count is at most maxNodes.
        // Also verifies that make/unmake restores the board and that the incremental
        // Zobrist hash matches a from-scratch calculation.
        public static bool RunSuite(long maxNodes, Action<string> output)
        {
            bool allPassed = true;
            long totalNodes = 0;
            var sw = Stopwatch.StartNew();

            foreach (var (name, fen, counts) in Suite)
            {
                var board = Board.FromFen(fen);
                string fenBefore = board.ToFen();
                ulong hashBefore = board.ZobristHash;

                for (int depth = 1; depth <= counts.Length; depth++)
                {
                    long expected = counts[depth - 1];
                    if (expected > maxNodes) break;

                    long actual = Run(board, depth);
                    totalNodes += actual;
                    bool ok = actual == expected;
                    allPassed &= ok;
                    output($"{(ok ? "PASS" : "FAIL")}  {name,-20} depth {depth}  expected {expected,12}  got {actual,12}");
                }

                if (board.ToFen() != fenBefore || board.ZobristHash != hashBefore)
                {
                    allPassed = false;
                    output($"FAIL  {name}: board state not restored after perft");
                }

                if (!HashConsistent(board, 3))
                {
                    allPassed = false;
                    output($"FAIL  {name}: incremental Zobrist hash differs from CalculateHash()");
                }
            }

            sw.Stop();
            output("");
            output(allPassed ? "All perft tests passed." : "SOME PERFT TESTS FAILED.");
            output($"Total nodes: {totalNodes}, time: {sw.ElapsedMilliseconds} ms, {Nps(totalNodes, sw)} nps");
            return allPassed;
        }

        // Walks the tree and checks the incremental hash against a full recomputation at every node
        private static bool HashConsistent(Board board, int depth)
        {
            if (board.ZobristHash != board.CalculateHash()) return false;
            if (depth == 0) return true;
            foreach (var move in MoveGen.GenerateLegalMoves(board))
            {
                var undo = MoveGen.MakeMove(board, move);
                bool ok = HashConsistent(board, depth - 1);
                MoveGen.UnmakeMove(board, undo);
                if (!ok) return false;
            }
            return true;
        }

        private static long Nps(long nodes, Stopwatch sw)
            => sw.ElapsedMilliseconds > 0 ? nodes * 1000 / sw.ElapsedMilliseconds : 0;
    }
}
