using UnityEngine;
using UnityEngine.UIElements;

namespace Sakura.Unity
{
    internal sealed class SakuraCompanionActivity
    {
        private static readonly Color Ink = new Color32(244, 232, 247, 255);
        private static readonly Color Pink = new Color32(255, 123, 176, 255);
        private static readonly Color Lilac = new Color32(176, 156, 250, 255);
        private readonly SakuraAvatarActions actions;
        private readonly SakuraBlossomRally game = new SakuraBlossomRally();
        private readonly VisualElement board, player, sakura, petal;
        private readonly Label score, status;
        private readonly Button play, stop;
        private IVisualElementScheduledItem tick;
        private double lastFrame;

        internal SakuraCompanionActivity(SakuraAvatarActions actions, VisualElement parent)
        {
            this.actions = actions;
            var card = new VisualElement();
            card.AddToClassList("card");
            parent.Add(card);
            var heading = new Label("Blossom Rally");
            heading.AddToClassList("card-title");
            card.Add(heading);
            AddDescription(card, "Return Sakura’s petal with your paddle. Move with the mouse, touch the court, or use the left and right arrow keys.");

            board = new VisualElement { name = "sakura-blossom-court", focusable = true, tabIndex = 0 };
            board.style.height = 216;
            board.style.marginTop = 6;
            board.style.marginBottom = 6;
            board.style.backgroundColor = (Color)new Color32(22, 17, 35, 255);
            board.style.overflow = Overflow.Hidden;
            board.style.borderTopLeftRadius = board.style.borderTopRightRadius = board.style.borderBottomLeftRadius = board.style.borderBottomRightRadius = 12;
            card.Add(board);

            var middle = new VisualElement { pickingMode = PickingMode.Ignore };
            middle.style.position = Position.Absolute;
            middle.style.top = Length.Percent(51);
            middle.style.width = Length.Percent(100);
            middle.style.height = 1;
            middle.style.backgroundColor = (Color)new Color32(104, 75, 129, 255);
            board.Add(middle);
            AddCourtLabel("SAKURA", .026f, Lilac);
            AddCourtLabel("YOU", .915f, Pink);
            sakura = Paddle(Lilac);
            player = Paddle(Pink);
            petal = new VisualElement { pickingMode = PickingMode.Ignore };
            petal.style.position = Position.Absolute;
            petal.style.width = petal.style.height = 16;
            petal.style.marginLeft = petal.style.marginTop = -8;
            petal.style.borderTopLeftRadius = petal.style.borderBottomRightRadius = 8;
            petal.style.borderTopRightRadius = petal.style.borderBottomLeftRadius = 3;
            petal.style.rotate = new Rotate(new Angle(34));
            petal.style.backgroundColor = Ink;
            board.Add(petal);

            score = new Label();
            score.style.color = Ink;
            card.Add(score);
            status = AddDescription(card, "Sakura serves first.");
            play = new Button(Start) { text = "Play rally" };
            stop = new Button(Stop) { text = "End rally" };
            stop.SetEnabled(false);
            card.Add(play);
            card.Add(stop);
            board.RegisterCallback<PointerMoveEvent>(e => MovePointer(e.localPosition.x));
            board.RegisterCallback<PointerDownEvent>(e => { board.Focus(); MovePointer(e.localPosition.x); });
            board.RegisterCallback<KeyDownEvent>(MoveKey);
            card.RegisterCallback<DetachFromPanelEvent>(_ => tick?.Pause());
            Draw();

            AddRoomShortcuts(parent);
        }

        private void AddRoomShortcuts(VisualElement parent)
        {
            if (actions == null) return;
            var card = new VisualElement();
            card.AddToClassList("card");
            parent.Add(card);
            var title = new Label("Room activities");
            title.AddToClassList("card-title");
            card.Add(title);
            var notice = AddDescription(card, "Use your enabled Companion room. Imported rooms use the chair, desk, and bed points you set in Background & stage items.");
            void Add(string label, string action, string playing, string missing)
            {
                card.Add(new Button(() => notice.text = actions.Act(action) ? playing : missing) { text = label });
            }
            Add("Sit in the chair", "sit", "Sakura is heading for the chair.", "Enable imported room motion and mark a chair point. Pause tracking first.");
            Add("Go to the desk", "desk", "Sakura is heading for the desk.", "Enable room motion and pause tracking. Imported rooms need a desk point.");
            Add("Rest in bed", "bed", "Sakura is heading to bed.", "Enable room motion and pause tracking. Imported rooms need a bed point.");
            Add("Return home", "home", "Sakura is returning home.", "Enable room motion with a rigged PMX or VRM character and pause tracking first.");
        }

        private static Label AddDescription(VisualElement parent, string text)
        {
            var label = new Label(text);
            label.AddToClassList("description");
            label.style.whiteSpace = WhiteSpace.Normal;
            parent.Add(label);
            return label;
        }

        private void AddCourtLabel(string text, float y, Color color)
        {
            var label = new Label(text) { pickingMode = PickingMode.Ignore };
            label.style.position = Position.Absolute;
            label.style.left = 12;
            label.style.top = Length.Percent(y * 100);
            label.style.fontSize = 10;
            label.style.color = color;
            board.Add(label);
        }

        private VisualElement Paddle(Color color)
        {
            var paddle = new VisualElement { pickingMode = PickingMode.Ignore };
            paddle.style.position = Position.Absolute;
            paddle.style.width = Length.Percent(SakuraBlossomRally.PaddleWidth * 100);
            paddle.style.height = 8;
            paddle.style.marginTop = -4;
            paddle.style.borderTopLeftRadius = paddle.style.borderTopRightRadius = paddle.style.borderBottomLeftRadius = paddle.style.borderBottomRightRadius = 4;
            paddle.style.backgroundColor = color;
            board.Add(paddle);
            return paddle;
        }

        private void MovePointer(float x)
        {
            if (!stop.enabledSelf || board.contentRect.width <= 0) return;
            game.Move(x / board.contentRect.width);
            Draw();
        }

        private void MoveKey(KeyDownEvent evt)
        {
            if (!stop.enabledSelf) return;
            if (evt.keyCode == KeyCode.LeftArrow) game.Move(game.PlayerX - .09f);
            else if (evt.keyCode == KeyCode.RightArrow) game.Move(game.PlayerX + .09f);
            else return;
            evt.StopPropagation();
            Draw();
        }

        private void Start()
        {
            game.Start();
            lastFrame = Time.unscaledTimeAsDouble;
            tick ??= board.schedule.Execute(Update).Every(16);
            tick.Resume();
            play.text = "Restart rally";
            stop.SetEnabled(true);
            status.text = "Sakura serves.";
            Draw();
            board.Focus();
        }

        private void Stop() => Finish($"Rally ended · {game.Score} returns.");

        private void Finish(string message)
        {
            tick?.Pause();
            play.text = "Play again";
            stop.SetEnabled(false);
            status.text = message;
        }

        private void Update()
        {
            double now = Time.unscaledTimeAsDouble;
            var turn = game.Advance((float)(now - lastFrame));
            lastFrame = now;
            switch (turn)
            {
                case SakuraBlossomRally.Turn.PlayerReturn:
                    status.text = "Nice return.";
                    break;
                case SakuraBlossomRally.Turn.SakuraReturn:
                    status.text = "Sakura sends it back.";
                    if (actions != null && !actions.Active)
                    {
                        actions.Viewport?.Expressions?.ReactToTouch(true);
                        actions.ReactToTouch(false);
                    }
                    break;
                case SakuraBlossomRally.Turn.Miss:
                    status.text = "Missed. Sakura serves again.";
                    break;
                case SakuraBlossomRally.Turn.Finished:
                    Finish($"Round complete · {game.Score} returns.");
                    break;
            }
            Draw();
        }

        private void Draw()
        {
            float offset = SakuraBlossomRally.PaddleWidth / 2f;
            player.style.left = Length.Percent((game.PlayerX - offset) * 100);
            player.style.top = Length.Percent(SakuraBlossomRally.PlayerLine * 100);
            sakura.style.left = Length.Percent(Mathf.Clamp(game.SakuraX - offset, 0f, 1f - (offset * 2)) * 100);
            sakura.style.top = Length.Percent(SakuraBlossomRally.SakuraLine * 100);
            petal.style.left = Length.Percent(game.BallX * 100);
            petal.style.top = Length.Percent(game.BallY * 100);
            if (!stop.enabledSelf && game.Lives == 0 && game.Score == 0 && play.text == "Play rally")
            {
                score.text = "3 lives per rally";
                return;
            }
            string current = $"Returns {game.Score}  ·  Lives {game.Lives}";
            if (score.text != current) score.text = current;
        }
    }
}
