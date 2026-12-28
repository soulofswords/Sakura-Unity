using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace Sakura.Unity
{
    // Small lounge games in the style of Blossom Rally: rock · paper · scissors,
    // coin & dice, guess the number, and tic-tac-toe against Sakura.
    internal sealed class SakuraLoungeGames
    {
        private static readonly Color Ink = new Color32(244, 232, 247, 255);
        private static readonly Color Pink = new Color32(255, 123, 176, 255);
        private static readonly Color Lilac = new Color32(176, 156, 250, 255);
        private readonly SakuraAvatarActions actions;
        private readonly VisualElement body;
        private readonly Label status, tally;
        private readonly Button[] pickers;
        private int active = -1;
        private int rpsScore, rpsRounds;
        private int guessTarget, guessTries;
        private TextField guessField;
        private Button guessButton;
        private int[] tttBoard = Array.Empty<int>();
        private Button[] tttCells = Array.Empty<Button>();
        private bool tttPlayerTurn = true;

        private static readonly string[] PickerNames = { "Rock · paper · scissors", "Coin & dice", "Guess the number", "Tic-tac-toe" };

        internal SakuraLoungeGames(SakuraAvatarActions actions, VisualElement parent)
        {
            this.actions = actions;
            var card = new VisualElement();
            card.AddToClassList("card");
            parent.Add(card);
            var heading = new Label("More games");
            heading.AddToClassList("card-title");
            card.Add(heading);
            AddDescription(card, actions == null
                ? "Load a model first to play against Sakura."
                : "Pick a game. Sakura keeps score, flips coins, rolls dice, and thinks two moves ahead at tic-tac-toe.");

            var row = new VisualElement { pickingMode = PickingMode.Ignore };
            row.AddToClassList("row");
            card.Add(row);
            pickers = new Button[PickerNames.Length];
            for (int i = 0; i < pickers.Length; i++)
            {
                int chosen = i;
                pickers[i] = new Button(() => Open(chosen)) { text = PickerNames[i] };
                row.Add(pickers[i]);
            }

            tally = AddDescription(card, "Choose a game to start.");
            body = new VisualElement();
            card.Add(body);
            status = AddDescription(card, "");
        }

        private void Open(int index)
        {
            if (active == index) return;
            active = index;
            body.Clear();
            tally.text = "Choose a game to start.";
            switch (index)
            {
                case 0:
                    rpsScore = 0; rpsRounds = 0;
                    var rps = new VisualElement { pickingMode = PickingMode.Ignore };
                    rps.AddToClassList("row");
                    rps.style.marginTop = 6;
                    string[] choices = { "Rock", "Paper", "Scissors" };
                    for (int c = 0; c < choices.Length; c++)
                    {
                        int cast = c;
                        rps.Add(new Button(() => RockPaperScissors(cast)) { text = choices[c] });
                    }
                    body.Add(rps);
                    break;
                case 1:
                    var luck = new VisualElement { pickingMode = PickingMode.Ignore };
                    luck.AddToClassList("row");
                    luck.style.marginTop = 6;
                    luck.Add(new Button(FlipCoin) { text = "Flip a coin" });
                    luck.Add(new Button(RollDice) { text = "Roll a die" });
                    body.Add(luck);
                    break;
                case 2:
                    NewNumberGuess();
                    break;
                case 3:
                    NewTicTacToe();
                    break;
            }
        }

        private void RockPaperScissors(int player)
        {
            int sakura = UnityEngine.Random.Range(0, 3);
            rpsRounds++;
            string result;
            if (player == sakura) result = "A draw — you both chose the same.";
            else if ((player + 2) % 3 == sakura) { result = "Sakura wins this one."; Mood("amused"); rpsScore++; }
            else { result = "You win!"; Mood("surprised"); }
            status.text = $"{result} Round {rpsRounds} · Sakura leads {rpsScore} to {rpsRounds - rpsScore}.";
        }

        private void FlipCoin()
        {
            bool heads = UnityEngine.Random.value < .5f;
            status.text = heads ? "Heads." : "Tails.";
            Mood(heads ? "happy" : "amused");
        }

        private void RollDice()
        {
            int face = UnityEngine.Random.Range(1, 7);
            status.text = $"The die shows {face}.";
            Mood(face == 6 ? "sparkle" : face == 1 ? "concerned" : "focused");
        }

        private void NewNumberGuess()
        {
            guessTarget = UnityEngine.Random.Range(1, 101);
            guessTries = 0;
            guessField = new TextField { label = "Guess 1 to 100", value = "", maxLength = 3 };
            guessButton = new Button(TryNumberGuess) { text = "Guess" };
            var row = new VisualElement { pickingMode = PickingMode.Ignore };
            row.AddToClassList("row");
            row.style.marginTop = 6;
            row.Add(guessField);
            row.Add(guessButton);
            row.Add(new Button(NewNumberGuess) { text = "New number" });
            body.Add(row);
            status.text = "I'm thinking of a number from 1 to 100.";
            Mood("curious");
        }

        private void TryNumberGuess()
        {
            if (guessField == null || !int.TryParse(guessField.value, out int guess) || guess < 1 || guess > 100)
            { status.text = "A whole number between 1 and 100, please."; return; }
            guessTries++;
            if (guess == guessTarget)
            {
                status.text = $"Got it on try {guessTries}. Well played — the number was {guessTarget}.";
                Mood("happy");
                guessField.value = "";
                guessButton.SetEnabled(false);
            }
            else if (guess < guessTarget)
            {
                status.text = guessTries >= 7 ? $"Too low. I'll tell you: it was {guessTarget}. Try again." : "Too low.";
                if (guessTries >= 7) NewNumberGuess();
            }
            else
            {
                status.text = guessTries >= 7 ? $"Too high. I'll tell you: it was {guessTarget}. Try again." : "Too high.";
                if (guessTries >= 7) NewNumberGuess();
            }
        }

        private void NewTicTacToe()
        {
            tttBoard = new int[9];
            tttCells = new Button[9];
            tttPlayerTurn = true;
            var board = new VisualElement();
            board.style.marginTop = 6;
            for (int r = 0; r < 3; r++)
            {
                var row = new VisualElement { pickingMode = PickingMode.Ignore };
                row.style.flexDirection = FlexDirection.Row;
                board.Add(row);
                for (int c = 0; c < 3; c++)
                {
                    int cell = r * 3 + c;
                    var button = new Button(() => TicTacMove(cell)) { text = "" };
                    button.style.width = button.style.height = 48;
                    button.style.fontSize = 20;
                    button.style.color = Ink;
                    tttCells[cell] = button;
                    row.Add(button);
                }
            }
            body.Clear();
            body.Add(board);
            body.Add(new Button(NewTicTacToe) { text = "New board" });
            status.text = "You play ✕. Sakura plays ◯. You start.";
            Mood("focused");
        }

        private void TicTacMove(int cell)
        {
            if (tttBoard[cell] != 0 || TicTacWinner() != 0 || !tttPlayerTurn) return;
            tttBoard[cell] = 1;
            MarkCell(cell, "✕", Pink);
            if (TicTacWinner() != 0 || TicTacFull()) { FinishTicTac(); return; }
            tttPlayerTurn = false;
            status.text = "Sakura is thinking…";
            body.schedule.Execute(() =>
            {
                int move = TicTacSakuraMove();
                tttBoard[move] = 2;
                MarkCell(move, "◯", Lilac);
                tttPlayerTurn = true;
                FinishTicTac();
            }).StartingIn(500);
        }

        private void MarkCell(int cell, string mark, Color color)
        {
            tttCells[cell].text = mark;
            tttCells[cell].style.color = color;
            tttCells[cell].SetEnabled(false);
        }

        private void FinishTicTac()
        {
            int winner = TicTacWinner();
            if (winner == 1) { status.text = "You win the board!"; Mood("surprised"); }
            else if (winner == 2) { status.text = "Sakura takes the board."; Mood("amused"); }
            else if (TicTacFull()) status.text = "A draw — the board is full.";
            if (winner != 0 || TicTacFull())
                for (int i = 0; i < tttCells.Length; i++) tttCells[i].SetEnabled(false);
        }

        private int TicTacWinner()
        {
            int[][] lines =
            {
                new[] { 0, 1, 2 }, new[] { 3, 4, 5 }, new[] { 6, 7, 8 },
                new[] { 0, 3, 6 }, new[] { 1, 4, 7 }, new[] { 2, 5, 8 },
                new[] { 0, 4, 8 }, new[] { 2, 4, 6 }
            };
            foreach (var line in lines)
                if (tttBoard[line[0]] != 0 && tttBoard[line[0]] == tttBoard[line[1]] && tttBoard[line[0]] == tttBoard[line[2]])
                    return tttBoard[line[0]];
            return 0;
        }

        private bool TicTacFull()
        {
            foreach (int value in tttBoard) if (value == 0) return false;
            return true;
        }

        // Win, block, center, opposite corner, then any free cell.
        private int TicTacSakuraMove()
        {
            int Best(int who)
            {
                int[][] lines =
                {
                    new[] { 0, 1, 2 }, new[] { 3, 4, 5 }, new[] { 6, 7, 8 },
                    new[] { 0, 3, 6 }, new[] { 1, 4, 7 }, new[] { 2, 5, 8 },
                    new[] { 0, 4, 8 }, new[] { 2, 4, 6 }
                };
                foreach (var line in lines)
                {
                    int marked = 0, empty = -1;
                    foreach (int cell in line)
                    {
                        if (tttBoard[cell] == who) marked++;
                        else if (tttBoard[cell] == 0) empty = cell;
                    }
                    if (marked == 2 && empty >= 0) return empty;
                }
                return -1;
            }
            int winning = Best(2);
            if (winning >= 0) return winning;
            int blocking = Best(1);
            if (blocking >= 0) return blocking;
            if (tttBoard[4] == 0) return 4;
            int[] corners = { 0, 2, 6, 8 };
            foreach (int corner in corners)
                if (tttBoard[corner] == 0 && tttBoard[8 - corner] == 1) return corner;
            var free = new System.Collections.Generic.List<int>();
            for (int i = 0; i < 9; i++) if (tttBoard[i] == 0) free.Add(i);
            return free[UnityEngine.Random.Range(0, free.Count)];
        }

        private void Mood(string mood)
        {
            actions?.Viewport?.Expressions?.SetReplyMood(mood, 4);
        }

        private static Label AddDescription(VisualElement parent, string text)
        {
            var label = new Label(text);
            label.AddToClassList("description");
            label.style.whiteSpace = WhiteSpace.Normal;
            parent.Add(label);
            return label;
        }
    }
}
