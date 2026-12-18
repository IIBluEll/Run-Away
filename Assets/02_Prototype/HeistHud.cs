using System.Collections.Generic;
using UnityEngine;

namespace RunAway.Prototype
{
    internal sealed class HeistHud_model
    {
        public int Seed { get; set; }
        public int Value { get; set; }
        public bool Debug { get; set; }
        public bool Detected { get; set; }
        public bool DecoyReady { get; set; }
        public bool PoliceInside { get; set; }
        public float PoliceTime { get; set; }
        public string Result { get; set; }
    }

    internal sealed class HeistHud_presenter
    {
        private readonly HeistHud_view VIEW = new();
        public HeistHud_model Model { get; } = new();

        public void Draw(Camera camera, IReadOnlyList<HeistObserver> observers)
        {
            VIEW.Draw(Model, camera, observers);
        }
    }

    internal sealed class HeistHud_view
    {
        private static readonly Color INK = new(0.035f, 0.055f, 0.078f, 0.96f);
        private static readonly Color TEXT = new(0.91f, 0.93f, 0.96f);
        private static readonly Color MUTED = new(0.63f, 0.71f, 0.77f);
        private static readonly Color GREEN = new(0.42f, 0.87f, 0.72f);
        private static readonly Color AMBER = new(1f, 0.76f, 0.36f);
        private GUIStyle _body;
        private GUIStyle _title;
        private GUIStyle _caption;

        public void Draw(HeistHud_model model, Camera camera, IReadOnlyList<HeistObserver> observers)
        {
            if (Event.current.type != EventType.Repaint)
            {
                return;
            }
            _body ??= MakeStyle(15, FontStyle.Normal);
            _title ??= MakeStyle(21, FontStyle.Bold);
            _caption ??= MakeStyle(12, FontStyle.Bold);
            if (model.Debug)
            {
                DrawSearch(camera, observers);
            }

            string dispatch = "No report";
            if (model.PoliceInside)
            {
                dispatch = "Police inside";
            }
            else if (model.PoliceTime >= 0f)
            {
                int seconds = Mathf.CeilToInt(model.PoliceTime);
                dispatch = $"Police  {seconds / 60:00}:{seconds % 60:00}";
            }

            Fill(new Rect(16, 16, 192, 78), INK);
            Label(new Rect(28, 24, 170, 24), "RUN AWAY", _title, TEXT);
            Label(new Rect(28, 50, 170, 17), $"SEED {model.Seed}", _caption, MUTED);
            Label(new Rect(28, 69, 170, 18), "Loot  $" + model.Value, _body, AMBER);
            Fill(new Rect(Screen.width - 192, 16, 176, 75), INK);
            Label(new Rect(Screen.width - 180, 25, 160, 24), dispatch, _body, model.PoliceTime < 0f ? TEXT : AMBER);
            Label(new Rect(Screen.width - 180, 53, 160, 22), model.Detected ? "SPOTTED" : "Out of sight", _caption, model.Detected ? AMBER : GREEN);

            DrawMapLabel(camera, HeistMap.ENTRY, "EXIT", GREEN);
            DrawMapLabel(camera, HeistMap.POLICE_ENTRY, "ENTRY", new Color(0.66f, 0.79f, 0.98f));

            Fill(new Rect(16, Screen.height - 55, Screen.width - 32, 40), INK);
            Label(new Rect(28, Screen.height - 48, Screen.width - 56, 15), $"WASD  Move     Shift  Sprint     E  Take / Extract     Q  Decoy {(model.DecoyReady ? "1/1" : "0/1")}", _caption, TEXT);
            Label(new Rect(28, Screen.height - 30, Screen.width - 56, 14), "R  Next seed     Shift + R  Replay seed     F3  Search debug", _caption, MUTED);

            if (!string.IsNullOrEmpty(model.Result))
            {
                float center = Screen.width * 0.5f;
                float top = Screen.height * 0.5f - 52f;
                Fill(new Rect(center - 158, top, 316, 104), INK);
                Label(new Rect(center - 140, top + 13, 280, 33), model.Result, _title, model.Result == "EXTRACTED" ? GREEN : AMBER);
                string detail = model.Result == "EXTRACTED" ? "Recovered  $" + model.Value : model.Result == "CAUGHT" ? "Loot and equipment are lost." : "Check the prototype configuration.";
                Label(new Rect(center - 140, top + 44, 280, 20), detail, _body, TEXT);
                Label(new Rect(center - 140, top + 72, 280, 18), "R  Next seed     Shift + R  Replay seed", _caption, MUTED);
            }
        }

        private void DrawMapLabel(Camera camera, Vector3 world, string caption, Color color)
        {
            Vector3 screen = camera.WorldToScreenPoint(world);
            Label(new Rect(screen.x - 16f, Screen.height - screen.y + 18f, 42, 19), caption, _caption, color);
        }

        private void DrawSearch(Camera camera, IReadOnlyList<HeistObserver> observers)
        {
            foreach (HeistObserver observer in observers)
            {
                Vector3 label = camera.WorldToScreenPoint(observer.transform.position);
                Label(new Rect(label.x + 14f, Screen.height - label.y - 24f, 120, 18), observer.Status, _caption, TEXT);
                HeistSearch search = observer.ActiveSearch;
                if (search == null)
                {
                    continue;
                }
                for (int i = 0; i < search.Points.Count; i++)
                {
                    float weight = search.Weights[i];
                    if (weight < 0.002f)
                    {
                        continue;
                    }
                    Vector3 point = camera.WorldToScreenPoint(search.Points[i]);
                    float strength = Mathf.Clamp01(weight * 20f);
                    float size = 5f + 10f * strength;
                    Fill(new Rect(point.x - size * 0.5f, Screen.height - point.y - size * 0.5f, size, size), new Color(1f, 0.55f, 0.16f, 0.20f + strength * 0.6f));
                }
            }
        }

        private static GUIStyle MakeStyle(int size, FontStyle style)
        {
            return new GUIStyle(GUI.skin.label) { fontSize = size, fontStyle = style, clipping = TextClipping.Overflow };
        }

        private static void Label(Rect rect, string text, GUIStyle style, Color color)
        {
            style.normal.textColor = color;
            GUI.Label(rect, text, style);
        }

        private static void Fill(Rect rect, Color color)
        {
            Color previous = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = previous;
        }
    }
}
