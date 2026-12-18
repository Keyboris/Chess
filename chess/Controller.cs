using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Chess;

namespace Controller_namespace
{
    public class Controller
    {
        public Board Board = new Board();

        private const int White = 0;
        private const int Human = 1; // Black = human

        public bool Ended   { get; private set; } = false;
        public int  Winner  { get; private set; } = -1; // -1=none, 0=white, 1=black, 2=draw

        private bool _paused = false;
        private bool _aiThinking = false;
        private Move _pendingPromoMove;

        private Agent _agent;
        public View_namespace.IChessView? View { get; set; }

        public Controller(Agent agent)
        {
            _agent = agent;
            Board.Reset();
        }

        public void StartGame()
        {
            ScheduleAiMoveIfNeeded();
        }

        // Called by the view when the human clicks a square
        public List<Move> GetLegalMovesFrom(int sq)
        {
            if (_paused || Ended || _aiThinking || Board.SideToMove != Human) return new List<Move>();
            return MoveGen.GenerateLegalMoves(Board)
                          .Where(m => m.From == sq).ToList();
        }

        public void ExecuteMove(Move move)
        {
            if (Ended || _paused || move.IsNull) return;

            // Human promotion: the move generator yields one move per promotion piece,
            // so pause and ask the view which one to play
            if (move.IsPromotion && Board.SideToMove == Human)
            {
                _paused = true;
                _pendingPromoMove = move;
                View?.ShowPromotionChoice(Human);
                return;
            }

            MoveGen.MakeMove(Board, move);
            View?.UpdateBoard(Board);
            CheckEndGame();
        }

        // Called by view after human picks a promotion piece
        public void HandlePromotionChoice(int pieceType)
        {
            if (!_paused) return;
            _paused = false;
            int promoPiece = Piece.Make(Human, pieceType);
            var promoMove  = new Move(
                _pendingPromoMove.From,
                _pendingPromoMove.To,
                MoveFlags.Promotion | (_pendingPromoMove.IsCapture ? MoveFlags.Capture : MoveFlags.Quiet),
                promoPiece);

            MoveGen.MakeMove(Board, promoMove);
            View?.UpdateBoard(Board);
            CheckEndGame(); // also schedules the AI reply
        }

        private void CheckEndGame()
        {
            string? drawReason = null;
            var legal = MoveGen.GenerateLegalMoves(Board);
            if (legal.Count == 0)
            {
                if (MoveGen.IsInCheck(Board, Board.SideToMove))
                {
                    Ended = true;
                    Winner = 1 - Board.SideToMove; // opponent wins
                    View?.ShowResult(Winner, "checkmate");
                    return;
                }
                drawReason = "stalemate";
            }
            else if (Board.RepetitionCount() >= 2) drawReason = "threefold repetition";
            else if (Board.IsFiftyMoveDraw)        drawReason = "50-move rule";
            else if (Board.IsInsufficientMaterial()) drawReason = "insufficient material";

            if (drawReason != null)
            {
                Ended = true;
                Winner = 2;
                View?.ShowResult(Winner, drawReason);
                return;
            }

            ScheduleAiMoveIfNeeded();
        }

        private void ScheduleAiMoveIfNeeded()
        {
            if (Ended || _aiThinking || Board.SideToMove != White) return;
            _aiThinking = true;
            GLib.Idle.Add(() => { _ = TriggerAiMove(); return false; });
        }

        private async Task TriggerAiMove()
        {
            // Search a copy: the search makes/unmakes moves, and the UI thread must
            // never observe (or modify) the board in the middle of that
            var snapshot = Board.Copy();
            Move best = await Task.Run(() => _agent.GetBestMove(snapshot));
            _aiThinking = false;
            ExecuteMove(best);
        }
    }
}
