using RunAway.Showcase;
using UnityEngine;

namespace RunAway.Prototype
{
    internal sealed class HeistRun_view
    {
        private static readonly Color SCREEN = new(0.045f, 0.07f, 0.085f);
        private static readonly Color PANEL = new(0.079f, 0.117f, 0.136f);
        private static readonly Color OUTLINE = new(0.13f, 0.21f, 0.23f);
        private static readonly Color MINT = new(0.54f, 0.89f, 0.75f);
        private static readonly Color AMBER = new(1f, 0.73f, 0.38f);
        private static readonly Color PAPER = new(0.91f, 0.94f, 0.87f);
        private static readonly Color MUTED = new(0.64f, 0.73f, 0.71f);
        private static readonly Rect[][] HOME_ROOMS = { HeistMap.GetHomeRooms(0), HeistMap.GetHomeRooms(1) };

        private GUIStyle _small;
        private GUIStyle _body;
        private GUIStyle _title;
        private GUIStyle _heading;
        private GUIStyle _buttonStyle;

        public int Draw(HeistRunProgress run, string startError)
        {
            _small ??= TextStyle(13, FontStyle.Bold, MUTED);
            _body ??= TextStyle(16, FontStyle.Normal, PAPER);
            _title ??= TextStyle(52, FontStyle.Bold, PAPER);
            _heading ??= TextStyle(26, FontStyle.Bold, PAPER);
            _buttonStyle ??= new GUIStyle(_small) { alignment = TextAnchor.MiddleCenter };
            _buttonStyle.normal.textColor = SCREEN;

            Fill(new Rect(0, 0, Screen.width, Screen.height), SCREEN);
            float scale = Mathf.Min(Screen.width / 1000f, Screen.height / 650f);
            Matrix4x4 original = GUI.matrix;
            GUI.matrix = original * Matrix4x4.TRS(new Vector3((Screen.width - 1000f * scale) * 0.5f, (Screen.height - 650f * scale) * 0.5f, 0f), Quaternion.identity, new Vector3(scale, scale, 1f));
            int choice = DrawContent(run, startError);
            GUI.matrix = original;
            return choice;
        }

        private int DrawContent(HeistRunProgress run, string startError)
        {
            Fill(new Rect(40, 39, 4, 75), MINT);
            GUI.Label(new Rect(58, 33, 600, 69), "RUN-AWAY", _title);
            GUI.Label(new Rect(60, 100, 600, 22), "FIRST PAYMENT  /  SMALL HOMES", _small);
            Fill(new Rect(651, 43, 309, 68), PANEL);
            GUI.Label(new Rect(671, 54, 260, 22), $"SECURED   {run.Cash:N0}    /    {HeistRunProgress.GOAL:N0}", _body);
            GUI.Label(new Rect(671, 83, 260, 18), $"ATTEMPTS LEFT   {run.Remaining} / {HeistRunProgress.MAX_ATTEMPTS}", _small);

            if (run.Ended)
            {
                Fill(new Rect(40, 148, 920, 410), PANEL);
                GUI.Label(new Rect(68, 244, 864, 40), run.Paid ? "Payment delivered" : "Payment missed", _heading);
                string result = run.Paid ? $"Paid {HeistRunProgress.GOAL:N0}   ·   Surplus {run.Cash:N0}" : $"Short {HeistRunProgress.GOAL - run.Cash:N0}   ·   All attempts used";
                GUI.Label(new Rect(68, 292, 864, 36), result, _body);
                return Button(new Rect(68, 377, 220, 48), "ENTER   NEW RUN", MINT) ? 2 : -1;
            }

            bool first = DrawCard(0, new Rect(40, 155, 445, 407), "Cedar Row", "A small residence with a straight central hall.", "Moderate take  350–450", "RESIDENT", MINT);
            bool second = DrawCard(1, new Rect(515, 155, 445, 407), "Juniper House", "An extra room and a guard on patrol.", "Higher take  450–650", "RESIDENT  +  GUARD", AMBER);
            string note = run.Interrupted ? "The interrupted job was recorded as an empty withdrawal." : "Both houses have a service exit. Find it during the job.";
            if (!string.IsNullOrEmpty(startError))
            {
                note = startError;
            }
            GUI.Label(new Rect(42, 585, 670, 22), note, _body);
            bool practice = Button(new Rect(755, 575, 205, 40), "P   PRACTICE", MINT);
            return first ? 0 : second ? 1 : practice ? 3 : -1;
        }

        private bool DrawCard(int homeIndex, Rect rect, string title, string detail, string take, string security, Color accent)
        {
            Fill(rect, PANEL);
            Fill(new Rect(rect.x, rect.y, rect.width, 3), accent);
            GUI.Label(new Rect(rect.x + 22, rect.y + 18, 400, 33), title, _heading);
            GUI.Label(new Rect(rect.x + 22, rect.y + 58, 400, 24), detail, _body);
            GUI.Label(new Rect(rect.x + 22, rect.y + 92, 400, 21), security, _small);
            DrawPlan(homeIndex, new Vector2(rect.x + 88, rect.y + 130), 11f);
            GUI.Label(new Rect(rect.x + 22, rect.y + 317, 400, 24), take, _body);
            return Button(new Rect(rect.x + 22, rect.y + 350, rect.width - 44, 42), $"{homeIndex + 1}   ENTER LOCATION", accent);
        }

        private static void DrawPlan(int homeIndex, Vector2 origin, float scale)
        {
            Rect hall = HeistMap.GetHomeHall(homeIndex);
            Fill(PlanRect(hall, origin, scale), OUTLINE);
            foreach (Rect room in HOME_ROOMS[homeIndex])
            {
                Rect display = PlanRect(room, origin, scale);
                Fill(display, MUTED);
                Fill(new Rect(display.x + 2f, display.y + 2f, display.width - 4f, display.height - 4f), SCREEN);
                if (homeIndex == 0)
                {
                    float doorY = Mathf.Approximately(room.yMax, hall.yMin) ? room.yMax : room.yMin;
                    Fill(PlanRect(new Rect(room.center.x - 1.15f, doorY - 0.19f, 2.3f, 0.38f), origin, scale), OUTLINE);
                }
                else
                {
                    float doorX = Mathf.Approximately(room.xMax, hall.xMin) ? room.xMax : room.xMin;
                    Fill(PlanRect(new Rect(doorX - 0.19f, room.center.y - 1.15f, 0.38f, 2.3f), origin, scale), OUTLINE);
                }
            }
            Rect entry = homeIndex == 0 ? new Rect(0f, hall.center.y - 0.64f, 0.43f, 1.28f) : new Rect(hall.center.x - 0.64f, 0f, 1.28f, 0.43f);
            Fill(PlanRect(entry, origin, scale), MINT);
        }

        private static Rect PlanRect(Rect room, Vector2 origin, float scale)
        {
            return new Rect(origin.x + room.xMin * scale, origin.y + (HeistMap.DEPTH - room.yMax) * scale, room.width * scale, room.height * scale);
        }

        private bool Button(Rect rect, string label, Color accent)
        {
            Fill(rect, rect.Contains(Event.current.mousePosition) ? PAPER : accent);
            return GUI.Button(rect, label, _buttonStyle);
        }

        private static void Fill(Rect rect, Color color)
        {
            Color previous = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = previous;
        }

        private static GUIStyle TextStyle(int size, FontStyle weight, Color color)
        {
            GUIStyle style = new(GUI.skin.label) { fontSize = size, fontStyle = weight };
            style.normal.textColor = color;
            return style;
        }
    }
}
