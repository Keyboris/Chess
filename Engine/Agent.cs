using System;
using System.Collections.Generic;
using System.Numerics;

namespace Chess
{
    // TT scores are stored relative to the node (see ScoreToTT / ScoreFromTT),
    // Depth is the *remaining* search depth of the stored result.
    struct TTEntry
    {
        public ulong Key;
        public Move BestMove;
        public int Score;
        public short Depth;
        public Bound Flag;

        public enum Bound : byte
        {
            None,
            Upper, // fail-low:  true score <= Score
            Lower, // fail-high: true score >= Score
            Exact
        }
    }

    public readonly record struct SearchResult(Move BestMove, int Score, int Depth, long Nodes, long TimeMs);

    public class Agent
    {
        // ---- Score constants ----
        public const int Infinity = 32000;
        public const int Mate = 30000;          // score of "mate at the root"; mated at ply p = -(Mate - p)
        public const int MateBound = Mate - 1000; // |score| >= MateBound means a forced mate was found
        public const int MaxPly = 128;

        // Fixed search depth in plies (no iterative deepening yet)
        public int DefaultDepth { get; set; } = 4;

        // About 48MB table (24-byte entries); size must be a power of two
        private const int TTSize = 1 << 21;
        private const int TTMask = TTSize - 1;
        private readonly TTEntry[] TTable = new TTEntry[TTSize];

        public long Nodes { get; private set; }

        public void ClearTT() => Array.Clear(TTable);

        public static bool IsMateScore(int score) => Math.Abs(score) >= MateBound;

        // Moves until mate, positive if the side to move mates, negative if it gets mated
        public static int MateInMoves(int score)
            => score > 0 ? (Mate - score + 1) / 2 : -(Mate + score + 1) / 2;

        public Move GetBestMove(Board board) => Search(board, DefaultDepth).BestMove;

        // ---- Root search ----
        public SearchResult Search(Board board, int depth)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Nodes = 0;
            depth = Math.Clamp(depth, 1, MaxPly - 1);

            var moves = MoveGen.GenerateLegalMoves(board);
            if (moves.Count == 0)
            {
                int score = MoveGen.IsInCheck(board, board.SideToMove) ? -Mate : 0;
                return new SearchResult(default, score, depth, 0, sw.ElapsedMilliseconds);
            }

            ref TTEntry entry = ref TTable[board.ZobristHash & TTMask];
            Move ttMove = entry.Key == board.ZobristHash ? entry.BestMove : default;
            OrderMoves(moves, board, ttMove);

            // Proper alpha-beta at the root: each move is searched with the window
            // narrowed by the best score found so far
            int alpha = -Infinity, beta = Infinity;
            Move best = moves[0];
            int bestScore = -Infinity;
            foreach (var move in moves)
            {
                var undo = MoveGen.MakeMove(board, move);
                int score = -Negamax(board, depth - 1, 1, -beta, -alpha);
                MoveGen.UnmakeMove(board, undo);

                if (score > bestScore)
                {
                    bestScore = score;
                    best = move;
                    if (score > alpha) alpha = score;
                }
            }

            StoreTT(board.ZobristHash, depth, 0, bestScore, TTEntry.Bound.Exact, best);
            return new SearchResult(best, bestScore, depth, Nodes, sw.ElapsedMilliseconds);
        }

        // ---- Negamax alpha-beta (fail-soft) ----
        // Scores are always from the point of view of the side to move.
        private int Negamax(Board board, int depth, int ply, int alpha, int beta)
        {
            Nodes++;

            // Draws: any repetition inside the search counts as a draw (standard simplification)
            if (board.RepetitionCount() > 0 || board.IsFiftyMoveDraw || board.IsInsufficientMaterial())
                return 0;

            if (ply >= MaxPly) return EvaluateRelative(board);

            // Transposition table lookup
            ulong key = board.ZobristHash;
            ref TTEntry entry = ref TTable[key & TTMask];
            Move ttMove = default;
            if (entry.Key == key)
            {
                ttMove = entry.BestMove;
                if (entry.Depth >= depth)
                {
                    int ttScore = ScoreFromTT(entry.Score, ply);
                    if (entry.Flag == TTEntry.Bound.Exact) return ttScore;
                    if (entry.Flag == TTEntry.Bound.Lower && ttScore >= beta) return ttScore;
                    if (entry.Flag == TTEntry.Bound.Upper && ttScore <= alpha) return ttScore;
                }
            }

            if (depth <= 0)
                return QSearch(board, ply, alpha, beta);

            var moves = MoveGen.GenerateLegalMoves(board);
            if (moves.Count == 0)
                return MoveGen.IsInCheck(board, board.SideToMove) ? -Mate + ply : 0;

            OrderMoves(moves, board, ttMove);

            int originalAlpha = alpha;
            int bestScore = -Infinity;
            Move bestMove = moves[0];
            foreach (var move in moves)
            {
                var undo = MoveGen.MakeMove(board, move);
                int score = -Negamax(board, depth - 1, ply + 1, -beta, -alpha);
                MoveGen.UnmakeMove(board, undo);

                if (score > bestScore)
                {
                    bestScore = score;
                    bestMove = move;
                    if (score > alpha)
                    {
                        alpha = score;
                        if (alpha >= beta) break; // beta cutoff
                    }
                }
            }

            var flag = bestScore >= beta ? TTEntry.Bound.Lower
                     : bestScore <= originalAlpha ? TTEntry.Bound.Upper
                     : TTEntry.Bound.Exact;
            StoreTT(key, depth, ply, bestScore, flag, bestMove);
            return bestScore;
        }

        // ---- Quiescence search (fail-soft) ----
        private int QSearch(Board board, int ply, int alpha, int beta)
        {
            Nodes++;
            if (ply >= MaxPly) return EvaluateRelative(board);

            bool inCheck = MoveGen.IsInCheck(board, board.SideToMove);
            List<Move> moves;
            int bestScore;

            if (inCheck)
            {
                // Standing pat is not allowed in check: every evasion must be tried,
                // otherwise checkmates at the horizon are scored as normal positions.
                if (board.RepetitionCount() > 0) return 0;
                moves = MoveGen.GenerateLegalMoves(board);
                if (moves.Count == 0) return -Mate + ply;
                bestScore = -Infinity;
            }
            else
            {
                int standPat = EvaluateRelative(board);
                if (standPat >= beta) return standPat;
                if (standPat > alpha) alpha = standPat;
                bestScore = standPat;
                moves = MoveGen.GenerateLegalMoves(board);
                moves.RemoveAll(m => !m.IsCapture && !m.IsPromotion);
            }

            OrderMoves(moves, board, default);

            foreach (var move in moves)
            {
                var undo = MoveGen.MakeMove(board, move);
                int score = -QSearch(board, ply + 1, -beta, -alpha);
                MoveGen.UnmakeMove(board, undo);

                if (score > bestScore)
                {
                    bestScore = score;
                    if (score > alpha)
                    {
                        alpha = score;
                        if (alpha >= beta) break;
                    }
                }
            }
            return bestScore;
        }

        // ---- Transposition table helpers ----
        private void StoreTT(ulong key, int depth, int ply, int score, TTEntry.Bound flag, Move move)
        {
            ref TTEntry entry = ref TTable[key & TTMask];
            entry.Key = key;
            entry.Depth = (short)depth;
            entry.Score = ScoreToTT(score, ply);
            entry.Flag = flag;
            entry.BestMove = move;
        }

        // Mate scores are stored as "mate in N from this node" rather than "from the root",
        // so they stay correct when the same position is reached at a different ply.
        private static int ScoreToTT(int score, int ply)
            => score >= MateBound ? score + ply : score <= -MateBound ? score - ply : score;

        private static int ScoreFromTT(int score, int ply)
            => score >= MateBound ? score - ply : score <= -MateBound ? score + ply : score;

        // ---- Move ordering ----
        private static void OrderMoves(List<Move> moves, Board board, Move ttMove)
        {
            if (moves.Count < 2) return;
            var keys = new int[moves.Count];
            for (int i = 0; i < moves.Count; i++)
                keys[i] = -MovePriority(moves[i], board, ttMove); // negate for descending order
            var arr = moves.ToArray();
            Array.Sort(keys, arr);
            for (int i = 0; i < arr.Length; i++) moves[i] = arr[i];
        }

        private static int MovePriority(Move move, Board board, Move ttMove)
        {
            if (!ttMove.IsNull && move == ttMove)
                return 10_000_000;
            int score = 0;
            if (move.IsCapture)
            {
                // MVV-LVA: most valuable victim first, least valuable attacker as tie-break
                int victim    = board.PieceOn(move.IsEnPassant ? (move.From / 8) * 8 + move.To % 8 : move.To);
                int aggressor = board.PieceOn(move.From);
                if (victim != Piece.None)
                    score += 1_000_000 + PieceValue(Piece.TypeOf(victim)) * 100 - PieceValue(Piece.TypeOf(aggressor)) / 10;
            }
            if (move.IsPromotion) score += 200_000 + PieceValue(Piece.TypeOf(move.PromoPiece));
            return score;
        }

        // Evaluation from the side to move's point of view (what negamax needs)
        private static int EvaluateRelative(Board board)
            => board.SideToMove == 0 ? Evaluate(board) : -Evaluate(board);

        // ---- Evaluation ----
        // Static evaluation from White's point of view, in centipawns
        public static int Evaluate(Board board)
        {
            int score = 0;
            int totalMaterial = 0;
            for (int i = 0; i < 12; i++)
            {
                if (i % 6 != 5) // exclude kings from material count for phase
                    totalMaterial += BitOperations.PopCount(board.BB[i]) * PieceValue(i % 6);
            }
            double phase = Math.Min(1.0, totalMaterial / 7800.0); // 7800 approx full material

            for (int i = 0; i < 12; i++)
            {
                ulong bb = board.BB[i];
                int color = i / 6; // 0=white, 1=black
                int type  = i % 6;
                int sign  = color == 0 ? 1 : -1;
                while (bb != 0)
                {
                    int sq = BitOperations.TrailingZeroCount(bb);
                    score += sign * (PieceValue(type) + PstValue(type, color, sq, phase));
                    bb &= bb - 1;
                }
            }
            return score;
        }

        private static int PieceValue(int type) => type switch
        {
            0 => 100,  // Pawn
            1 => 320,  // Knight
            2 => 330,  // Bishop
            3 => 500,  // Rook
            4 => 900,  // Queen
            5 => 20000,// King
            _ => 0
        };

        // Piece-square tables: indexed [rank][file], white's perspective (rank 7 = white back rank)
        // For black we mirror the rank.
        private static int PstValue(int type, int color, int sq, double phase)
        {
            int rank = sq / 8;
            int file = sq % 8;
            // Mirror for white: white's back rank is rank 7, so we flip
            int r = color == 0 ? 7 - rank : rank;
            return type switch
            {
                0 => PawnPst[r, file],
                1 => KnightPst[r, file],
                2 => BishopPst[r, file],
                3 => RookPst[r, file],
                4 => QueenPst[r, file],
                5 => (int)(phase * KingMidPst[r, file] + (1 - phase) * KingEndPst[r, file]),
                _ => 0
            };
        }

        #region PST Tables (rank 0 = own back rank, rank 7 = opponent back rank)
        static readonly int[,] PawnPst = {
            { 0,  0,  0,  0,  0,  0,  0,  0},
            { 1,  1,  1, -1, -1,  1,  1,  1},
            { 5,  5,  5,  7,  7,  5,  5,  5},
            { 6,  6,  8, 10, 10,  8,  6,  6},
            { 8,  8, 10, 20, 20, 10,  8,  8},
            {14, 15, 20, 30, 30, 20, 15, 14},
            {50, 50, 50, 50, 50, 50, 50, 50},
            { 0,  0,  0,  0,  0,  0,  0,  0},
        };
        static readonly int[,] KnightPst = {
            {-50,-40,-30,-30,-30,-30,-40,-50},
            {-40,-20,  0,  0,  0,  0,-20,-40},
            {-30,  0, 10, 15, 15, 10,  0,-30},
            {-30,  5, 15, 20, 20, 15,  5,-30},
            {-30,  0, 15, 20, 20, 15,  0,-30},
            {-30,  5, 10, 15, 15, 10,  5,-30},
            {-40,-20,  0,  5,  5,  0,-20,-40},
            {-50,-40,-30,-30,-30,-30,-40,-50},
        };
        static readonly int[,] BishopPst = {
            {-20,-10,-10,-10,-10,-10,-10,-20},
            {-10,  5,  0,  0,  0,  0,  5,-10},
            {-10, 10, 10, 10, 10, 10, 10,-10},
            {-10,  0, 10, 10, 10, 10,  0,-10},
            {-10,  5,  5, 10, 10,  5,  5,-10},
            {-10,  0,  5, 10, 10,  5,  0,-10},
            {-10,  0,  0,  0,  0,  0,  0,-10},
            {-20,-10,-10,-10,-10,-10,-10,-20},
        };
        static readonly int[,] RookPst = {
            { 0,  0,  0,  5,  5,  0,  0,  0},
            {-5,  0,  0,  0,  0,  0,  0, -5},
            {-5,  0,  0,  0,  0,  0,  0, -5},
            {-5,  0,  0,  0,  0,  0,  0, -5},
            {-5,  0,  0,  0,  0,  0,  0, -5},
            {-5,  0,  0,  0,  0,  0,  0, -5},
            { 5, 10, 10, 10, 10, 10, 10,  5},
            { 0,  0,  0,  0,  0,  0,  0,  0},
        };
        static readonly int[,] QueenPst = {
            {-20,-10,-10, -5, -5,-10,-10,-20},
            {-10,  0,  5,  0,  0,  0,  0,-10},
            {-10,  5,  5,  5,  5,  5,  0,-10},
            {  0,  0,  5,  5,  5,  5,  0, -5},
            { -5,  0,  5,  5,  5,  5,  0, -5},
            {-10,  0,  5,  5,  5,  5,  0,-10},
            {-10,  0,  0,  0,  0,  0,  0,-10},
            {-20,-10,-10, -5, -5,-10,-10,-20},
        };
        static readonly int[,] KingMidPst = {
            { 20, 30, 10,  0,  0, 10, 30, 20},
            { 20, 20,  0,  0,  0,  0, 20, 20},
            {-10,-20,-20,-20,-20,-20,-20,-10},
            {-20,-30,-30,-40,-40,-30,-30,-20},
            {-30,-40,-40,-50,-50,-40,-40,-30},
            {-30,-40,-40,-50,-50,-40,-40,-30},
            {-30,-40,-40,-50,-50,-40,-40,-30},
            {-30,-40,-40,-50,-50,-40,-40,-30},
        };
        static readonly int[,] KingEndPst = {
            {-50,-30,-30,-30,-30,-30,-30,-50},
            {-30,-15,-10,  0,  0,-10,-15,-30},
            {-30,-10, 20, 30, 30, 20,-10,-30},
            {-30,-10, 30, 40, 40, 30,-10,-30},
            {-30,-10, 30, 40, 40, 30,-10,-30},
            {-30,-10, 20, 30, 30, 20,-10,-30},
            {-30,-20,-10,  0,  0,-10,-20,-30},
            {-50,-40,-30,-20,-20,-30,-40,-50},
        };
        #endregion
    }
}
