using System.Collections.Generic;
using UnityEngine;

namespace RunAway.Prototype
{
    internal sealed class SearchPreview_model
    {
        public readonly Vector3[] SIGHT_EDGE = new Vector3[25];
        private readonly float[] SECTION_WEIGHTS = new float[HeistMotionPrediction.SECTION_COUNT];
        private readonly List<int> GHOSTS = new(5);
        public Camera Camera { get; set; }
        public HeistSearch Search { get; set; }
        public Vector3 PlayerPosition { get; set; }
        public Vector3 PlayerDirection { get; set; }
        public IReadOnlyList<int> Ghosts => GHOSTS;
        public float PeakWeight { get; private set; }
        public Vector3 Eye { get; private set; }
        public Vector3? LastSeen { get; set; }
        public Vector3? Destination { get; set; }
        public string GuardStatus { get; set; }
        public string Message { get; set; }
        public float Detection { get; set; }
        public bool ShowWeights { get; set; }
        public bool Automatic { get; set; }
        public bool Paused { get; set; }
        public bool Captured { get; set; }

        public void UpdateGhosts()
        {
            GHOSTS.Clear();
            PeakWeight = 0f;
            if (!ShowWeights || Search?.MotionPrediction == null)
            {
                return;
            }
            HeistMotionPrediction prediction = Search.MotionPrediction;
            PeakWeight = prediction.PeakWeight;
            for (int i = 0; i < SECTION_WEIGHTS.Length; i++)
            {
                SECTION_WEIGHTS[i] = prediction.SectionWeights[i];
            }

            // Show a representative candidate for each plausible room or corridor section.
            while (GHOSTS.Count < 5)
            {
                int bestSection = -1;
                float bestWeight = 0.037f;
                for (int i = 0; i < SECTION_WEIGHTS.Length; i++)
                {
                    if (SECTION_WEIGHTS[i] > bestWeight)
                    {
                        bestSection = i;
                        bestWeight = SECTION_WEIGHTS[i];
                    }
                }
                if (bestSection < 0)
                {
                    break;
                }
                int candidate = prediction.SectionPeaks[bestSection];
                SECTION_WEIGHTS[bestSection] = 0f;
                bool separated = true;
                foreach (int ghost in GHOSTS)
                {
                    if ((Search.Points[candidate] - Search.Points[ghost]).sqrMagnitude < 2.25f)
                    {
                        separated = false;
                        break;
                    }
                }
                if (separated)
                {
                    GHOSTS.Add(candidate);
                }
            }
        }

        public void UpdateSight(Vector3 eye, Vector3 forward, float range, float angle)
        {
            Eye = eye;
            for (int i = 0; i < SIGHT_EDGE.Length; i++)
            {
                float yaw = Mathf.Lerp(-angle * 0.5f, angle * 0.5f, i / (float)(SIGHT_EDGE.Length - 1));
                Vector3 direction = Quaternion.AngleAxis(yaw, Vector3.up) * forward;
                float distance = Physics.Raycast(eye, direction, out RaycastHit hit, range, HeistMap.OBSTACLES, QueryTriggerInteraction.Ignore) ? hit.distance : range;
                SIGHT_EDGE[i] = eye + direction * distance;
            }
        }
    }

    internal sealed class SearchPreview_presenter
    {
        private readonly SearchPreview_view VIEW = new();
        public SearchPreview_model Model { get; } = new();

        public void Draw()
        {
            VIEW.Draw(Model);
        }
    }

    internal sealed class SearchPreview_view
    {
        private static readonly Color PANEL = new(0.04f, 0.06f, 0.08f, 0.97f);
        private static readonly Color TEXT = new(0.91f, 0.95f, 0.98f);
        private static readonly Color MUTED = new(0.61f, 0.71f, 0.80f);
        private static readonly Color HEAT = new(1f, 0.56f, 0.18f);
        private static readonly Color VISION = new(0.94f, 0.77f, 0.36f, 0.58f);
        private static readonly Color LAST_SEEN = new(0.54f, 0.92f, 0.83f);
        private static readonly Color DESTINATION = new(0.53f, 0.76f, 1f);
        private static readonly Color CHECKED = new(0.43f, 0.68f, 0.89f);
        private static readonly Color PLAYER = new(0.31f, 0.93f, 0.82f);
        private static readonly Color STOPPED_PLAYER = new(0.83f, 0.68f, 1f);
        private GUIStyle _heading;
        private GUIStyle _small;
        private GUIStyle _mapText;

        public void Draw(SearchPreview_model model)
        {
            if (Event.current.type != EventType.Repaint)
            {
                return;
            }

            _heading ??= MakeStyle(22, FontStyle.Bold);
            _small ??= MakeStyle(13, FontStyle.Bold);
            _mapText ??= MakeStyle(12, FontStyle.Bold);
            if (model.Camera != null)
            {
                DrawRooms(model.Camera);
                if (model.ShowWeights && model.Search != null)
                {
                    DrawWeights(model);
                }
                DrawSight(model);
                if (model.ShowWeights && model.Search != null)
                {
                    DrawGhosts(model);
                }
                DrawPlayerGlyph(model.Camera, model.PlayerPosition, model.PlayerDirection, PLAYER);
                if (model.LastSeen.HasValue)
                {
                    DrawMarker(model.Camera, model.LastSeen.Value, LAST_SEEN, "Last seen");
                }
                if (model.Destination.HasValue)
                {
                    DrawMarker(model.Camera, model.Destination.Value, DESTINATION, "Search target");
                }
            }

            DrawPanel(model);
        }

        private void DrawPanel(SearchPreview_model model)
        {
            Fill(new Rect(0f, 0f, Screen.width, 64f), PANEL);
            Label(new Rect(18f, 10f, 250f, 30f), "Search AI Preview", _heading, TEXT);
            Label(new Rect(19f, 40f, 260f, 16f), model.Automatic ? "SCRIPTED ROUTE" : "MANUAL CONTROL", _small, MUTED);
            if (!string.IsNullOrEmpty(model.Message))
            {
                Label(new Rect(285f, 12f, 490f, 28f), model.Message, _small, HEAT);
            }
            else
            {
                string status = model.Captured ? "CAUGHT" : model.Paused ? "PAUSED  /  " + model.GuardStatus : model.GuardStatus;
                float right = Mathf.Max(232f, Screen.width - 233f);
                Label(new Rect(right, 10f, 210f, 23f), status, _small, TEXT);
                float detection = Mathf.Clamp01(model.Detection);
                Fill(new Rect(right, 38f, 124f, 5f), new Color(0.20f, 0.26f, 0.32f));
                Fill(new Rect(right, 38f, 124f * detection, 5f), HEAT);
                Label(new Rect(right + 131f, 32f, 84f, 17f), "DETECTION", _mapText, MUTED);
                HeistMotionPrediction prediction = model.Search?.MotionPrediction;
                if (prediction != null && Screen.width >= 640)
                {
                    string speedLabel = prediction.ObservedSpeed is float speed ? $"{speed:0.0} m/s" : "UNKNOWN";
                    Label(new Rect(239f, 17f, 220f, 22f), $"LAST SPEED  {speedLabel}", _small, TEXT);
                    if (model.ShowWeights)
                    {
                        Label(new Rect(239f, 40f, 156f, 16f), $"STOPPED  {prediction.StoppedShare:P0}", _small, STOPPED_PLAYER);
                    }
                }
            }

            Fill(new Rect(0f, Screen.height - 55f, Screen.width, 55f), PANEL);
            Label(new Rect(18f, Screen.height - 48f, Screen.width - 36f, 18f), "WASD  Move     Shift  Run     T  Replay demo     R  Reset     Space  Pause     F3  Heatmap", _small, TEXT);
            Legend(19f, "Guard vision", VISION);
            Legend(129f, "Last seen", LAST_SEEN);
            Legend(226f, "Likelihood", HEAT);
            Legend(324f, "Predicted player", PLAYER);
            Legend(449f, "Recently checked", CHECKED);
            Legend(573f, "Search target", DESTINATION);
            if (Screen.width >= 815)
            {
                Legend(679f, "Stopped candidate", STOPPED_PLAYER);
            }
        }

        private void Legend(float x, string label, Color color)
        {
            float y = Screen.height - 22f;
            Fill(new Rect(x, y + 4f, 8f, 8f), color);
            Label(new Rect(x + 12f, y, 151f, 18f), label, _mapText, MUTED);
        }

        private void DrawRooms(Camera camera)
        {
            for (int column = 0; column < 4; column++)
            {
                Vector2 north = ScreenPoint(camera, new Vector3(1f + column * 6f, 0f, 14.9f));
                Vector2 south = ScreenPoint(camera, new Vector3(1f + column * 6f, 0f, 1.1f));
                Label(new Rect(north.x, north.y - 9f, 60f, 20f), $"ROOM {(char)('A' + column)}", _mapText, MUTED);
                Label(new Rect(south.x, south.y - 9f, 60f, 20f), $"ROOM {(char)('E' + column)}", _mapText, MUTED);
            }
        }

        private static void DrawWeights(SearchPreview_model model)
        {
            HeistSearch search = model.Search;
            HeistMotionPrediction motionPrediction = search.MotionPrediction;
            float cellSize = Screen.height / (model.Camera.orthographicSize * 2f);
            for (int i = 0; i < search.Weights.Count; i++)
            {
                bool currentlyVisible = motionPrediction != null && motionPrediction.IsCurrentlyVisible(i);
                float relative = model.PeakWeight > 0f && !currentlyVisible ? search.Weights[i] / model.PeakWeight : 0f;
                float checkedFade = motionPrediction != null ? Mathf.Clamp01(1f - (Time.time - motionPrediction.LastReduced[i]) / HeistMotionPrediction.CheckVisualTime) : 0f;
                if (relative < 0.006f && checkedFade <= 0f)
                {
                    continue;
                }
                Vector2 point = ScreenPoint(model.Camera, search.Points[i]);
                float size = cellSize * 0.98f;
                if (relative >= 0.006f)
                {
                    Color heat = HEAT;
                    heat.a = 0.33f * Mathf.Sqrt(relative);
                    Fill(new Rect(point.x - size * 0.5f, point.y - size * 0.5f, size, size), heat);
                }
                if (checkedFade > 0f)
                {
                    Color checkedColor = CHECKED;
                    checkedColor.a = checkedFade * 0.45f;
                    float mark = cellSize * 0.20f;
                    DrawLine(point + new Vector2(-mark, 0f), point + new Vector2(-mark * 0.25f, mark * 0.65f), checkedColor, 1.4f);
                    DrawLine(point + new Vector2(-mark * 0.25f, mark * 0.65f), point + new Vector2(mark, -mark * 0.55f), checkedColor, 1.4f);
                }
            }
        }

        private static void DrawGhosts(SearchPreview_model model)
        {
            HeistSearch search = model.Search;
            HeistMotionPrediction prediction = search.MotionPrediction;
            foreach (int candidate in model.Ghosts)
            {
                float strength = Mathf.Sqrt(search.Weights[candidate] / model.PeakWeight);
                bool mostlyStopped = prediction != null && prediction.StoppedWeights[candidate] > search.Weights[candidate] * 0.5f;
                Color color = mostlyStopped ? STOPPED_PLAYER : PLAYER;
                color.a = Mathf.Lerp(0.39f, 0.81f, strength);
                Vector3 direction = mostlyStopped ? Vector3.forward : (prediction?.GetHeading(candidate) ?? Vector3.forward);
                DrawPlayerGlyph(model.Camera, search.Points[candidate], direction, color);
            }
        }

        private static void DrawPlayerGlyph(Camera camera, Vector3 position, Vector3 direction, Color color)
        {
            Vector2 point = ScreenPoint(camera, position);
            float size = Screen.height * 0.64f / (camera.orthographicSize * 2f);
            Matrix4x4 before = GUI.matrix;
            GUIUtility.RotateAroundPivot(Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg, point);
            Fill(new Rect(point.x - size * 0.21f, point.y - size * 0.54f, size * 0.42f, size * 0.38f), color);
            Fill(new Rect(point.x - size * 0.42f, point.y - size * 0.12f, size * 0.84f, size * 0.50f), color);
            Fill(new Rect(point.x - size * 0.30f, point.y + size * 0.42f, size * 0.22f, size * 0.25f), color);
            Fill(new Rect(point.x + size * 0.08f, point.y + size * 0.42f, size * 0.22f, size * 0.25f), color);
            GUI.matrix = before;
        }

        private static void DrawSight(SearchPreview_model model)
        {
            Vector2 eye = ScreenPoint(model.Camera, model.Eye);
            Vector2 previous = ScreenPoint(model.Camera, model.SIGHT_EDGE[0]);
            DrawLine(eye, previous, VISION, 1f);
            for (int i = 1; i < model.SIGHT_EDGE.Length; i++)
            {
                Vector2 point = ScreenPoint(model.Camera, model.SIGHT_EDGE[i]);
                DrawLine(previous, point, VISION, 1f);
                previous = point;
            }
            DrawLine(eye, previous, VISION, 1f);
        }

        private void DrawMarker(Camera camera, Vector3 world, Color color, string caption)
        {
            Vector2 point = ScreenPoint(camera, world);
            Fill(new Rect(point.x - 8f, point.y - 1f, 16f, 2f), color);
            Fill(new Rect(point.x - 1f, point.y - 8f, 2f, 16f), color);
            float labelWidth = caption == "Last seen" ? 69f : 94f;
            Fill(new Rect(point.x + 10f, point.y - 11f, labelWidth, 20f), PANEL);
            Label(new Rect(point.x + 14f, point.y - 11f, labelWidth, 20f), caption, _mapText, color);
        }

        private static Vector2 ScreenPoint(Camera camera, Vector3 world)
        {
            Vector3 point = camera.WorldToScreenPoint(world);
            return new Vector2(point.x, Screen.height - point.y);
        }

        private static void DrawLine(Vector2 start, Vector2 end, Color color, float thickness)
        {
            Vector2 offset = end - start;
            if (offset.sqrMagnitude < 0.01f)
            {
                return;
            }
            Matrix4x4 before = GUI.matrix;
            GUIUtility.RotateAroundPivot(Mathf.Atan2(offset.y, offset.x) * Mathf.Rad2Deg, start);
            Fill(new Rect(start.x, start.y - thickness * 0.5f, offset.magnitude, thickness), color);
            GUI.matrix = before;
        }

        private static GUIStyle MakeStyle(int size, FontStyle style)
        {
            return new GUIStyle(GUI.skin.label) { fontSize = size, fontStyle = style };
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
