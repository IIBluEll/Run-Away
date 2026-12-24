using System.Collections.Generic;
using RunAway.AI;
using RunAway.Showcase;
using UnityEngine;

namespace RunAway.Prototype
{
    internal sealed class HeistHud_model
    {
        public const float FOOTSTEP_PULSE_DURATION = 0.8f;

        public int Seed { get; set; }
        public int Value { get; set; }
        public int TotalAvailableValue { get; set; }
        public int Cash { get; set; }
        public int AttemptsLeft { get; set; }
        public bool PaymentMade { get; set; }
        public bool RunEnded { get; set; }
        public bool Practice { get; set; }
        public bool Debug { get; set; }
        public bool Hidden { get; set; }
        public bool Detected { get; set; }
        public bool SuspiciousGlance { get; set; }
        public bool DecoyReady { get; set; }
        public bool PoliceInside { get; set; }
        public float PoliceTime { get; set; }
        public string LatestDispatchSummary { get; set; } = string.Empty;
        public string InitialDispatchSummary { get; set; } = string.Empty;
        public string Result { get; set; }
        public string ContextPrompt { get; set; } = string.Empty;
        public float ChannelProgress { get; set; }
        public Vector3 PlayerPosition { get; set; }
        public Queue<(Vector3 Position, float ExpiresAt)> FootstepPulses { get; } = new();
        public int SelectedObserverIndex { get; set; }
        public HeistMapTopology Topology { get; set; }
        public string LayoutSummary { get; set; } = string.Empty;
        public Vector3 EntryPosition { get; set; }
        public bool ServiceExitFound { get; set; }
        public Vector3 ServiceExitPosition { get; set; }
        public Vector3 PoliceEntryPosition { get; set; }
        public PoliceTeamCoordinator PoliceCoordinator { get; set; }
        public HeistDebugLogBuffer DebugLogs { get; set; }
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
        private static readonly Color INK = new(0.035f, 0.055f, 0.078f, 0.94f);
        private static readonly Color PANEL_DARK = new(0.025f, 0.040f, 0.058f, 0.90f);
        private static readonly Color TEXT = new(0.91f, 0.93f, 0.96f);
        private static readonly Color MUTED = new(0.63f, 0.71f, 0.77f);
        private static readonly Color GREEN = new(0.42f, 0.87f, 0.72f);
        private static readonly Color AMBER = new(1f, 0.76f, 0.36f);
        private static readonly Color RED = new(1f, 0.44f, 0.38f);
        private static readonly Color HEAT = new(1f, 0.56f, 0.18f);
        private static readonly Color CHECKED = new(0.43f, 0.68f, 0.89f);
        private static readonly Color MOVING_GHOST = new(0.31f, 0.93f, 0.82f);
        private static readonly Color STOPPED_GHOST = new(0.83f, 0.68f, 1f);
        private static readonly Color VISION = new(0.94f, 0.77f, 0.36f, 0.45f);

        private readonly Vector3[] _sightEdgeScratch = new Vector3[19];
        private readonly List<int> _ghostScratch = new(5);
        private float[] _sectionWeightScratch = new float[8];

        private GUIStyle _body;
        private GUIStyle _title;
        private GUIStyle _caption;
        private GUIStyle _monoSmall;

        public void Draw(HeistHud_model model, Camera camera, IReadOnlyList<HeistObserver> observers)
        {
            if (Event.current.type != EventType.Repaint)
            {
                return;
            }
            _body ??= MakeStyle(14, FontStyle.Normal);
            _title ??= MakeStyle(20, FontStyle.Bold);
            _caption ??= MakeStyle(12, FontStyle.Bold);
            _monoSmall ??= MakeStyle(11, FontStyle.Normal);

            DrawRoomLabels(camera, model);

            if (model.Debug)
            {
                DrawDebugWorldOverlays(model, camera, observers);
            }
            else
            {
                if (string.IsNullOrEmpty(model.Result))
                {
                    DrawFootstepPulses(camera, model);
                }
                DrawObservableActorCues(camera, observers);
            }

            DrawPlayerPrompt(camera, model);
            DrawTopHudPanels(model);

            if (model.Debug)
            {
                DrawDebugInspectorPanel(model, observers);
                DrawDebugTransitionLog(model);
            }

            DrawBottomControlsBar(model);
            DrawResultModal(model);
        }

        private void DrawTopHudPanels(HeistHud_model model)
        {
            string dispatch = "No report";
            Color dispatchColor = TEXT;
            if (model.PoliceInside)
            {
                dispatch = "Police on site";
                dispatchColor = RED;
            }
            else if (model.PoliceTime >= 0f)
            {
                int seconds = Mathf.CeilToInt(model.PoliceTime);
                dispatch = $"Police  {seconds / 60:00}:{seconds % 60:00}";
                dispatchColor = AMBER;
            }

            Fill(new Rect(16, 16, 253, 108), INK);
            Label(new Rect(28, 22, 225, 24), "RUN-AWAY", _title, TEXT);
            string cash = model.Practice ? $"Practice take  {model.Value:N0}" : $"Secured  {model.Cash:N0}   ·   Carrying  {model.Value:N0}";
            Label(new Rect(28, 51, 225, 18), cash, _body, AMBER);
            string goal = model.Practice ? "Find loot and a way out" : model.PaymentMade ? "Payment delivered" : $"Short {HeistRunProgress.GOAL - model.Cash:N0}   ·   {model.AttemptsLeft} attempts left";
            Label(new Rect(28, 77, 225, 18), goal, _caption, MUTED);
            if (model.Debug)
            {
                Label(new Rect(28, 101, 225, 16), $"Seed {model.Seed}   ·   On site {model.TotalAvailableValue:N0}", _monoSmall, MUTED);
            }

            Fill(new Rect(Screen.width - 216, 16, 200, 84), INK);
            Label(new Rect(Screen.width - 204, 23, 178, 22), dispatch, _body, dispatchColor);

            string stealthLabel = model.Detected
                ? "SPOTTED!"
                : model.Hidden
                    ? "Hidden in Closet"
                    : model.SuspiciousGlance
                        ? "Being noticed..."
                        : "Out of sight";
            Color stealthColor = model.Detected
                ? RED
                : model.SuspiciousGlance
                    ? AMBER
                    : GREEN;
            Label(new Rect(Screen.width - 204, 48, 178, 18), stealthLabel, _caption, stealthColor);
            if (!string.IsNullOrEmpty(model.LatestDispatchSummary))
            {
                Label(new Rect(Screen.width - 204, 69, 178, 16), model.LatestDispatchSummary, _monoSmall, MUTED);
            }
        }

        private void DrawBottomControlsBar(HeistHud_model model)
        {
            Fill(new Rect(16, Screen.height - 56, Screen.width - 32, 42), INK);
            Label(
                new Rect(28, Screen.height - 49, Screen.width - 56, 16),
                $"WASD Move   Shift Sprint   E Open/Take/Close/Hide/Extract   Q Decoy {(model.DecoyReady ? "1/1" : "0/1")}",
                _caption,
                TEXT);
            string secondLine = model.Debug
                ? "Esc Withdraw   F3 Hide debug   Tab Cycle NPC   P Spawn police now"
                : "Esc Withdraw   ·   Follow footsteps and look for the service door";
            if (model.Practice)
            {
                secondLine = "Practice  ·  Open, take, close. Try Q to draw attention away, then find the service door.";
            }
            Label(new Rect(28, Screen.height - 30, Screen.width - 56, 15), secondLine, _monoSmall, MUTED);
        }

        private void DrawResultModal(HeistHud_model model)
        {
            if (string.IsNullOrEmpty(model.Result))
            {
                return;
            }
            float center = Screen.width * 0.5f;
            float top = Screen.height * 0.5f - 94f;
            Fill(new Rect(center - 208, top, 416, 188), INK);
            string result = model.Result == "EXTRACTED" ? "Extracted" : model.Result == "CAUGHT" ? "Caught" : "Withdrew";
            Label(new Rect(center - 188, top + 14, 376, 32), result, _title, model.Result == "EXTRACTED" ? GREEN : model.Result == "CAUGHT" ? RED : AMBER);
            string recovered = model.Result == "EXTRACTED" ? $"Recovered {model.Value:N0}" : $"Lost {model.Value:N0}   ·   Recovered 0";
            Label(new Rect(center - 188, top + 52, 376, 22), recovered, _body, TEXT);
            string progression = model.Practice ? "Practice complete" : model.PaymentMade ? $"Paid {HeistRunProgress.GOAL:N0}   ·   Surplus {model.Cash:N0}" : $"Secured {model.Cash:N0}   ·   Short {HeistRunProgress.GOAL - model.Cash:N0}   ·   {model.AttemptsLeft} attempts left";
            Label(new Rect(center - 188, top + 82, 376, 22), progression, _body, AMBER);
            string incident = string.IsNullOrEmpty(model.InitialDispatchSummary) ? "No report filed" : $"{model.InitialDispatchSummary}  →  Police {(model.PoliceInside ? "arrived" : "dispatched")}";
            Label(new Rect(center - 188, top + 116, 376, 19), incident, _caption, MUTED);
            Label(new Rect(center - 188, top + 151, 376, 18), model.RunEnded ? "Enter   Payment result" : "Enter   Choose next location", _caption, GREEN);
        }

        private void DrawRoomLabels(Camera camera, HeistHud_model model)
        {
            DrawMapLabel(camera, model.EntryPosition, "EXIT", GREEN);
            if (model.ServiceExitFound)
            {
                DrawMapLabel(camera, model.ServiceExitPosition, "SERVICE", GREEN);
            }
            if (model.Debug)
            {
                DrawMapLabel(camera, model.PoliceEntryPosition, "POLICE", new Color(0.66f, 0.79f, 0.98f));
            }
            if (model.Topology == null)
            {
                return;
            }
            for (int i = 0; i < model.Topology.Sections.Count; i++)
            {
                HeistSectionInfo sec = model.Topology.Sections[i];
                if (sec.IsCorridor)
                {
                    continue;
                }
                Vector3 labelPos = new(sec.Bounds.xMin + 0.65f, 0f, sec.Bounds.yMax - 0.62f);
                Vector2 pt = ScreenPoint(camera, labelPos);
                Label(new Rect(pt.x, pt.y - 8f, 128f, 16f), sec.DisplayLabel, _monoSmall, new Color(0.55f, 0.65f, 0.74f, 0.75f));
            }
        }

        private static void DrawFootstepPulses(Camera camera, HeistHud_model model)
        {
            const int SEGMENTS = 24;
            float now = Time.time;
            foreach (var pulse in model.FootstepPulses)
            {
                float remaining = pulse.ExpiresAt - now;
                if (remaining <= 0f)
                {
                    continue;
                }

                float opacity = Mathf.Clamp01(remaining / HeistHud_model.FOOTSTEP_PULSE_DURATION);
                float worldRadius = Mathf.Lerp(1.05f, 0.35f, opacity);
                Vector2 center = ScreenPoint(camera, pulse.Position);
                Vector2 first = ScreenPoint(camera, pulse.Position + Vector3.right * worldRadius);
                float radius = Vector2.Distance(center, first);
                Color color = new(0.52f, 0.82f, 1f, opacity);
                Vector2 previous = first;
                for (int segment = 1; segment < SEGMENTS; segment++)
                {
                    float angle = segment * (2f * Mathf.PI / SEGMENTS);
                    Vector2 next = center + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
                    DrawLine(previous, next, color, 3f);
                    previous = next;
                }
                DrawLine(previous, first, color, 3f);
            }
        }

        private void DrawPlayerPrompt(Camera camera, HeistHud_model model)
        {
            if (string.IsNullOrEmpty(model.ContextPrompt) || !string.IsNullOrEmpty(model.Result))
            {
                return;
            }
            Vector2 pt = ScreenPoint(camera, model.PlayerPosition);
            Rect box = new(pt.x - 74f, pt.y + 18f, 148f, model.ChannelProgress > 0f ? 28f : 20f);
            Fill(box, PANEL_DARK);
            Label(new Rect(box.x + 6f, box.y + 2f, box.width - 12f, 16f), model.ContextPrompt, _monoSmall, GREEN);
            if (model.ChannelProgress > 0f)
            {
                Fill(new Rect(box.x + 6f, box.y + 20f, box.width - 12f, 4f), new Color(0.2f, 0.28f, 0.34f));
                Fill(new Rect(box.x + 6f, box.y + 20f, (box.width - 12f) * model.ChannelProgress, 4f), AMBER);
            }
        }

        // Section 12.1: Normal play shows only observable physical cues (sleeping, standing up, hands up, calling phone, pursuit).
        private void DrawObservableActorCues(Camera camera, IReadOnlyList<HeistObserver> observers)
        {
            for (int i = 0; i < observers.Count; i++)
            {
                HeistObserver obs = observers[i];
                string cue = GetFairObservableCue(obs);
                if (string.IsNullOrEmpty(cue))
                {
                    continue;
                }
                Vector2 pt = ScreenPoint(camera, obs.transform.position);
                Color cueColor = obs.Status == "CHASE" || cue.StartsWith("CALLING") ? RED : AMBER;
                Fill(new Rect(pt.x + 12f, pt.y - 22f, 108f, 17f), PANEL_DARK);
                Label(new Rect(pt.x + 16f, pt.y - 21f, 102f, 16f), cue, _monoSmall, cueColor);
            }
        }

        private static string GetFairObservableCue(HeistObserver obs)
        {
            string sub = obs.DisplayStatus;
            if (obs.Role == HEIST_ROLE.CIVILIAN)
            {
                if (sub == "SLEEP")
                {
                    return "ZZZ (Asleep)";
                }
                if (sub == "WATCH_TV")
                {
                    return "Watching TV";
                }
                if (sub == "GETTING UP")
                {
                    return "Getting up...";
                }
                if (sub == "NOTICE")
                {
                    return "?!";
                }
                if (sub == "HANDS UP")
                {
                    return "Hands up!";
                }
                if (sub.StartsWith("CALLING"))
                {
                    return sub;
                }
                if (sub == "FLEE")
                {
                    return "Fleeing!";
                }
            }
            else if (obs.Role == HEIST_ROLE.GUARD || obs.Role == HEIST_ROLE.POLICE)
            {
                if (obs.Status == "CHASE")
                {
                    return "PURSUING!";
                }
                if (sub.StartsWith("OBSERVE"))
                {
                    return "?";
                }
                if (sub.StartsWith("CHECK CLOSET"))
                {
                    return "Checking closet";
                }
            }
            else if (obs.Role == HEIST_ROLE.CAMERA)
            {
                if (sub.StartsWith("LOCKING"))
                {
                    return "CCTV ALERT!";
                }
            }
            return string.Empty;
        }

        // Section 12.1: Debug mode renders sight cones, prediction heatmap, moving/stopped ghosts, checked marks, and police room checkpoints.
        private void DrawDebugWorldOverlays(HeistHud_model model, Camera camera, IReadOnlyList<HeistObserver> observers)
        {
            // 1. Police mandatory room checkpoints
            if (model.PoliceCoordinator != null)
            {
                IReadOnlyList<RoomSearchRecord> rooms = model.PoliceCoordinator.Rooms;
                for (int r = 0; r < rooms.Count; r++)
                {
                    RoomSearchRecord room = rooms[r];
                    for (int c = 0; c < room.CheckPoints.Count; c++)
                    {
                        RoomCheckPointState cp = room.CheckPoints[c];
                        Vector2 p = ScreenPoint(camera, cp.Definition.Position);
                        Color col = cp.IsCleared
                            ? GREEN
                            : cp.Definition.RequiresInteraction
                                ? STOPPED_GHOST
                                : new Color(0.95f, 0.82f, 0.32f, 0.78f);
                        float sz = cp.Definition.RequiresInteraction ? 8f : 6f;
                        Fill(new Rect(p.x - sz * 0.5f, p.y - sz * 0.5f, sz, sz), col);
                    }
                }
            }

            // 2. Determine which search heatmap to highlight (selected NPC if searching, else first active searching NPC)
            HeistObserver selected = model.SelectedObserverIndex >= 0 && model.SelectedObserverIndex < observers.Count
                ? observers[model.SelectedObserverIndex]
                : null;
            HeistSearch activeSearch = selected?.ActiveSearch;
            if (activeSearch == null)
            {
                for (int i = 0; i < observers.Count; i++)
                {
                    if (observers[i].ActiveSearch != null)
                    {
                        activeSearch = observers[i].ActiveSearch;
                        break;
                    }
                }
            }

            if (activeSearch != null)
            {
                DrawPredictionHeatmapAndGhosts(camera, activeSearch);
            }

            // 3. Sight cones, destinations, and debug labels for each observer
            for (int i = 0; i < observers.Count; i++)
            {
                HeistObserver obs = observers[i];
                bool isSelected = i == model.SelectedObserverIndex;
                DrawObserverSightCone(camera, obs, isSelected);

                if (obs.Agent != null && obs.Agent.isOnNavMesh && obs.Agent.hasPath)
                {
                    Vector2 from = ScreenPoint(camera, obs.transform.position);
                    Vector2 to = ScreenPoint(camera, obs.Agent.destination);
                    DrawLine(from, to, new Color(0.53f, 0.76f, 1f, isSelected ? 0.8f : 0.35f), isSelected ? 1.8f : 1f);
                }

                Vector2 pt = ScreenPoint(camera, obs.transform.position);
                string tag = $"{(isSelected ? "▶ " : "")}{obs.name}: {obs.DisplayStatus}";
                Fill(new Rect(pt.x + 12f, pt.y - 24f, 168f, 17f), PANEL_DARK);
                Label(new Rect(pt.x + 16f, pt.y - 23f, 162f, 16f), tag, _monoSmall, isSelected ? GREEN : TEXT);
            }
        }

        private void DrawObserverSightCone(Camera camera, HeistObserver obs, bool isSelected)
        {
            if (obs.EyeTrans == null || obs.Config == null)
            {
                return;
            }
            if (obs.RoleBrain is CivilianAI civ && obs.DisplayStatus == "SLEEP")
            {
                return;
            }
            Vector3 eye = obs.EyeTrans.position;
            Vector3 forward = obs.transform.forward;
            float range = obs.Config.SightRange;
            float angle = obs.Config.HorizontalSightAngle;
            for (int i = 0; i < _sightEdgeScratch.Length; i++)
            {
                float yaw = Mathf.Lerp(-angle * 0.5f, angle * 0.5f, i / (float)(_sightEdgeScratch.Length - 1));
                Vector3 dir = Quaternion.AngleAxis(yaw, Vector3.up) * forward;
                float dist = Physics.Raycast(eye, dir, out RaycastHit hit, range, HeistMap.OBSTACLES, QueryTriggerInteraction.Ignore) ? hit.distance : range;
                _sightEdgeScratch[i] = eye + dir * dist;
            }

            Color coneCol = isSelected ? new Color(0.98f, 0.84f, 0.38f, 0.75f) : VISION;
            Vector2 eyePt = ScreenPoint(camera, eye);
            Vector2 prev = ScreenPoint(camera, _sightEdgeScratch[0]);
            DrawLine(eyePt, prev, coneCol, 1f);
            for (int i = 1; i < _sightEdgeScratch.Length; i++)
            {
                Vector2 cur = ScreenPoint(camera, _sightEdgeScratch[i]);
                DrawLine(prev, cur, coneCol, 1f);
                prev = cur;
            }
            DrawLine(eyePt, prev, coneCol, 1f);
        }

        private void DrawPredictionHeatmapAndGhosts(Camera camera, HeistSearch search)
        {
            HeistMotionPrediction prediction = search.MotionPrediction;
            float peak = prediction != null ? prediction.PeakWeight : 0.05f;
            float cellSize = Screen.height / (camera.orthographicSize * 2f);

            for (int i = 0; i < search.Points.Count; i++)
            {
                bool visibleNow = prediction != null && prediction.IsCurrentlyVisible(i);
                float relative = peak > 0f && !visibleNow ? search.Weights[i] / peak : 0f;
                float checkedFade = prediction != null
                    ? Mathf.Clamp01(1f - (Time.time - prediction.LastReduced[i]) / HeistMotionPrediction.CheckVisualTime)
                    : 0f;
                if (relative < 0.008f && checkedFade <= 0f)
                {
                    continue;
                }

                Vector2 pt = ScreenPoint(camera, search.Points[i]);
                float sz = cellSize * 0.94f;
                if (relative >= 0.008f)
                {
                    Color heat = HEAT;
                    heat.a = 0.34f * Mathf.Sqrt(Mathf.Clamp01(relative));
                    Fill(new Rect(pt.x - sz * 0.5f, pt.y - sz * 0.5f, sz, sz), heat);
                }
                if (checkedFade > 0f)
                {
                    Color chk = CHECKED;
                    chk.a = checkedFade * 0.5f;
                    float mark = cellSize * 0.20f;
                    DrawLine(pt + new Vector2(-mark, 0f), pt + new Vector2(-mark * 0.25f, mark * 0.65f), chk, 1.4f);
                    DrawLine(pt + new Vector2(-mark * 0.25f, mark * 0.65f), pt + new Vector2(mark, -mark * 0.55f), chk, 1.4f);
                }
            }

            if (prediction == null || peak <= 0f)
            {
                return;
            }

            // Compute top moving (mint) and stopped (purple) representative ghosts per section.
            if (_sectionWeightScratch.Length != prediction.SectionCount)
            {
                _sectionWeightScratch = new float[prediction.SectionCount];
            }
            for (int s = 0; s < prediction.SectionCount; s++)
            {
                _sectionWeightScratch[s] = prediction.SectionWeights[s];
            }
            _ghostScratch.Clear();
            while (_ghostScratch.Count < 4)
            {
                int bestSec = -1;
                float bestW = 0.037f;
                for (int s = 0; s < _sectionWeightScratch.Length; s++)
                {
                    if (_sectionWeightScratch[s] > bestW)
                    {
                        bestW = _sectionWeightScratch[s];
                        bestSec = s;
                    }
                }
                if (bestSec < 0)
                {
                    break;
                }
                int idx = prediction.SectionPeaks[bestSec];
                _sectionWeightScratch[bestSec] = 0f;
                if (idx >= 0)
                {
                    _ghostScratch.Add(idx);
                }
            }

            for (int g = 0; g < _ghostScratch.Count; g++)
            {
                int idx = _ghostScratch[g];
                bool stopped = prediction.StoppedWeights[idx] > search.Weights[idx] * 0.5f;
                Color ghostCol = stopped ? STOPPED_GHOST : MOVING_GHOST;
                ghostCol.a = 0.72f;
                Vector2 gp = ScreenPoint(camera, search.Points[idx]);
                Fill(new Rect(gp.x - 6f, gp.y - 6f, 12f, 12f), ghostCol);
            }
        }

        private void DrawDebugInspectorPanel(HeistHud_model model, IReadOnlyList<HeistObserver> observers)
        {
            if (observers.Count == 0)
            {
                return;
            }
            int idx = Mathf.Clamp(model.SelectedObserverIndex, 0, observers.Count - 1);
            HeistObserver obs = observers[idx];
            IHeistRoleBrain brain = obs.RoleBrain;
            if (brain == null)
            {
                return;
            }

            Rect panel = new(16f, 108f, 326f, 254f);
            Fill(panel, PANEL_DARK);
            float x = panel.x + 10f;
            float y = panel.y + 8f;

            Label(new Rect(x, y, 306f, 18f), $"[Tab] NPC {idx + 1}/{observers.Count}: {obs.name} ({brain.Role})", _caption, GREEN);
            y += 19f;
            Label(new Rect(x, y, 306f, 16f), $"Alert: {brain.AlertStageLabel}   |   State: {brain.SubStatusLabel}", _monoSmall, TEXT);
            y += 17f;

            HeistClue clue = brain.LatestClue;
            string clueLine = clue != null
                ? $"Last Clue: #{clue.ClueId} {clue.Label} ({Time.time - clue.OccurredTime:0.1}s ago)"
                : "Last Clue: (none)";
            Label(new Rect(x, y, 306f, 16f), clueLine, _monoSmall, AMBER);
            y += 17f;

            Label(new Rect(x, y, 306f, 16f), brain.ExtraDebugLine, _monoSmall, MUTED);
            y += 20f;

            UtilityDecisionGovernor gov = brain.DecisionGovernor;
            if (gov != null)
            {
                Label(new Rect(x, y, 306f, 16f), $"Top Utility Candidates (Lock {gov.RemainingLockTime:0.2f}s, Streak {gov.ConsecutiveChallengerWins}/2):", _caption, TEXT);
                y += 16f;
                if (gov.TopCandidates.Count == 0)
                {
                    Label(new Rect(x + 6f, y, 296f, 15f), "- (forced state / no utility eval yet)", _monoSmall, MUTED);
                    y += 15f;
                }
                else
                {
                    for (int i = 0; i < gov.TopCandidates.Count; i++)
                    {
                        UtilityCandidate c = gov.TopCandidates[i];
                        Label(
                            new Rect(x + 6f, y, 300f, 15f),
                            $"{i + 1}. [{c.Score:0.0}pt] {c.Summary} ({c.PathLength:0.1}m)",
                            _monoSmall,
                            i == 0 ? GREEN : TEXT);
                        y += 15f;
                    }
                }

                if (gov.RejectedCandidates.Count > 0)
                {
                    y += 3f;
                    Label(new Rect(x, y, 306f, 15f), "Filtered / Rejected:", _caption, MUTED);
                    y += 15f;
                    for (int i = 0; i < Mathf.Min(2, gov.RejectedCandidates.Count); i++)
                    {
                        RejectedCandidateInfo rej = gov.RejectedCandidates[i];
                        Label(new Rect(x + 6f, y, 300f, 14f), $"x {rej.Summary}: {rej.Reason}", _monoSmall, new Color(0.85f, 0.56f, 0.52f));
                        y += 14f;
                    }
                }
            }
        }

        private void DrawDebugTransitionLog(HeistHud_model model)
        {
            if (model.DebugLogs == null || model.DebugLogs.Records.Count == 0)
            {
                return;
            }
            IReadOnlyList<StateTransitionRecord> records = model.DebugLogs.Records;
            int showCount = Mathf.Min(7, records.Count);
            float height = 24f + showCount * 14f;
            Rect box = new(Screen.width - 376f, Screen.height - 64f - height, 360f, height);
            Fill(box, PANEL_DARK);
            Label(new Rect(box.x + 8f, box.y + 4f, 344f, 16f), "Recent State Transitions", _caption, AMBER);
            float y = box.y + 21f;
            for (int i = records.Count - showCount; i < records.Count; i++)
            {
                StateTransitionRecord r = records[i];
                string cluePart = r.ClueId > 0 ? $" [Clue#{r.ClueId}]" : "";
                Label(
                    new Rect(box.x + 8f, y, 344f, 14f),
                    $"[{r.Time:00.0}s] {r.ActorName}: {r.FromState}->{r.ToState}{cluePart} ({r.Reason})",
                    _monoSmall,
                    TEXT);
                y += 14f;
            }
        }

        private void DrawMapLabel(Camera camera, Vector3 world, string caption, Color color)
        {
            Vector3 screen = camera.WorldToScreenPoint(world);
            Label(new Rect(screen.x - 18f, Screen.height - screen.y + 18f, 56, 19), caption, _caption, color);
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
