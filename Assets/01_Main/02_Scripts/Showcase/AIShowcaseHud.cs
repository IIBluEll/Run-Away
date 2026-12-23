using System.Collections.Generic;
using RunAway.AI;
using UnityEngine;

namespace RunAway.Showcase
{
    internal sealed class AIShowcase_model
    {
        private readonly List<int> GHOSTS = new(5);
        private float[] _sectionWeights = new float[12];

        public Camera Camera { get; set; }
        public HeistMapTopology Topology { get; set; }
        public string LayoutSummary { get; set; } = string.Empty;
        public int UnreachableRoomCount { get; set; }
        public Vector3 EntryPosition { get; set; }
        public Vector3 PoliceEntryPosition { get; set; }
        public IReadOnlyList<HeistObserver> Observers { get; set; }
        public int SelectedObserverIndex { get; set; }
        public PoliceTeamCoordinator PoliceCoordinator { get; set; }
        public HeistDebugLogBuffer DebugLogs { get; set; }
        public HeistSearch Search { get; set; }

        public int Seed { get; set; }
        public int LootValue { get; set; }
        public int TotalAvailableLoot { get; set; }
        public bool DecoyReady { get; set; }
        public bool Hidden { get; set; }
        public bool PlayerPresent { get; set; }
        public bool ObservationOnly { get; set; }
        public bool ShowcaseControls { get; set; }
        public AI_SHOWCASE_SCENARIO Scenario { get; set; }
        public bool Detected { get; set; }
        public bool SuspiciousGlance { get; set; }
        public bool PoliceInside { get; set; }
        public float PoliceTime { get; set; } = -1f;
        public string LatestDispatchSummary { get; set; } = string.Empty;

        public Vector3 PlayerPosition { get; set; }
        public Vector3 PlayerDirection { get; set; }
        public string ContextPrompt { get; set; } = string.Empty;
        public float ChannelProgress { get; set; }
        public IReadOnlyList<int> Ghosts => GHOSTS;
        public float PeakWeight { get; private set; }
        public Vector3? LastSeen { get; set; }
        public Vector3? Destination { get; set; }
        public string GuardStatus { get; set; } = string.Empty;
        public string Message { get; set; } = string.Empty;
        public string Result { get; set; } = string.Empty;
        public float Detection { get; set; }
        public bool ShowWeights { get; set; }
        public bool Automatic { get; set; }
        public bool Paused { get; set; }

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
            if (_sectionWeights.Length != prediction.SectionCount)
            {
                _sectionWeights = new float[prediction.SectionCount];
            }
            for (int i = 0; i < _sectionWeights.Length; i++)
            {
                _sectionWeights[i] = prediction.SectionWeights[i];
            }

            while (GHOSTS.Count < 5)
            {
                int bestSection = -1;
                float bestWeight = 0.037f;
                for (int i = 0; i < _sectionWeights.Length; i++)
                {
                    if (_sectionWeights[i] > bestWeight)
                    {
                        bestSection = i;
                        bestWeight = _sectionWeights[i];
                    }
                }
                if (bestSection < 0)
                {
                    break;
                }
                int candidate = prediction.SectionPeaks[bestSection];
                _sectionWeights[bestSection] = 0f;
                if (candidate < 0)
                {
                    continue;
                }
                bool separated = true;
                for (int g = 0; g < GHOSTS.Count; g++)
                {
                    if ((Search.Points[candidate] - Search.Points[GHOSTS[g]]).sqrMagnitude < 2.25f)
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
    }

    internal sealed class AIShowcase_presenter
    {
        private readonly AIShowcase_view VIEW = new();
        public AIShowcase_model Model { get; } = new();

        public void Draw()
        {
            VIEW.Draw(Model);
        }
    }

    internal sealed class AIShowcase_view
    {
        private static readonly Color PANEL = new(0.04f, 0.06f, 0.08f, 0.96f);
        private static readonly Color PANEL_CARD = new(0.025f, 0.042f, 0.060f, 0.90f);
        private static readonly Color TEXT = new(0.91f, 0.95f, 0.98f);
        private static readonly Color MUTED = new(0.61f, 0.71f, 0.80f);
        private static readonly Color GREEN = new(0.40f, 0.88f, 0.74f);
        private static readonly Color AMBER = new(1f, 0.77f, 0.36f);
        private static readonly Color RED = new(1f, 0.45f, 0.38f);
        private static readonly Color HEAT = new(1f, 0.56f, 0.18f);
        private static readonly Color VISION = new(0.94f, 0.77f, 0.36f, 0.42f);
        private static readonly Color VISION_SELECTED = new(0.98f, 0.84f, 0.38f, 0.75f);
        private static readonly Color LAST_SEEN = new(0.54f, 0.92f, 0.83f);
        private static readonly Color DESTINATION = new(0.53f, 0.76f, 1f);
        private static readonly Color CHECKED = new(0.43f, 0.68f, 0.89f);
        private static readonly Color PLAYER = new(0.31f, 0.93f, 0.82f);
        private static readonly Color STOPPED_PLAYER = new(0.83f, 0.68f, 1f);

        private readonly Vector3[] SIGHT_EDGE_SCRATCH = new Vector3[21];
        private GUIStyle _heading;
        private GUIStyle _small;
        private GUIStyle _mapText;
        private GUIStyle _mono;

        public void Draw(AIShowcase_model model)
        {
            if (Event.current.type != EventType.Repaint)
            {
                return;
            }

            _heading ??= MakeStyle(19, FontStyle.Bold);
            _small ??= MakeStyle(13, FontStyle.Bold);
            _mapText ??= MakeStyle(11, FontStyle.Bold);
            _mono ??= MakeStyle(11, FontStyle.Normal);

            if (model.Camera != null)
            {
                DrawRoomsAndZones(model);
                if (model.ShowWeights)
                {
                    DrawPoliceCheckPoints(model);
                    if (model.Search != null)
                    {
                        DrawWeights(model);
                    }
                    DrawAllObserverSightCones(model);
                    if (model.Search != null)
                    {
                        DrawGhosts(model);
                    }
                    if (model.LastSeen.HasValue)
                    {
                        DrawMarker(model.Camera, model.LastSeen.Value, LAST_SEEN, "Last seen");
                    }
                    if (model.Destination.HasValue)
                    {
                        DrawMarker(model.Camera, model.Destination.Value, DESTINATION, "Target");
                    }
                    DrawDebugActorTags(model);
                }
                else
                {
                    DrawFairObservableCues(model);
                }

                if (model.PlayerPresent && !model.Hidden)
                {
                    DrawPlayerGlyph(model.Camera, model.PlayerPosition, model.PlayerDirection, PLAYER);
                }
                DrawPlayerContextPrompt(model);
            }

            DrawTopHeader(model);
            if (model.ShowWeights)
            {
                DrawInspectorPanel(model);
                DrawTransitionLogPanel(model);
            }
            DrawBottomBar(model);
            DrawResultModal(model);
        }

        private void DrawTopHeader(AIShowcase_model model)
        {
            Fill(new Rect(0f, 0f, Screen.width, 66f), PANEL);
            string scenarioTitle = model.Scenario switch
            {
                AI_SHOWCASE_SCENARIO.CIVILIAN_REPORT => "Civilian Report",
                AI_SHOWCASE_SCENARIO.GUARD_EVIDENCE => "Guard Evidence",
                AI_SHOWCASE_SCENARIO.PREDICTIVE_SEARCH => "Predictive Search",
                AI_SHOWCASE_SCENARIO.POLICE_SWEEP => "Police Room Sweep",
                _ => "Integrated Heist"
            };
            Label(new Rect(16f, 8f, 300f, 26f), model.ShowcaseControls ? scenarioTitle : "Run-Away Procedural Heist", _heading, TEXT);
            string modeLabel = model.Paused ? "PAUSED" : model.ObservationOnly ? "OBSERVE  [ENTER TO JOIN]" : model.Automatic ? "DEMO ROUTE" : "MANUAL PLAY";
            string layoutTag = string.IsNullOrEmpty(model.LayoutSummary) ? string.Empty : $"   ·   {model.LayoutSummary}";
            Label(new Rect(17f, 34f, 320f, 16f), $"SEED {model.Seed}{layoutTag}   ·   {modeLabel}", _mapText, MUTED);
            string warnTag = model.UnreachableRoomCount > 0 ? $"   [WARN: {model.UnreachableRoomCount} UNREACHABLE]" : string.Empty;
            Label(new Rect(17f, 48f, 320f, 16f), $"LOOT  ${model.LootValue} / ${model.TotalAvailableLoot}    DECOY {(model.DecoyReady ? "1/1" : "0/1")}{warnTag}", _mapText, model.UnreachableRoomCount > 0 ? RED : AMBER);

            if (!string.IsNullOrEmpty(model.Message))
            {
                Label(new Rect(16f, 70f, Screen.width - 32f, 26f), model.Message, _small, HEAT);
                return;
            }

            // Center telemetry: Police dispatch + active search prediction stats
            string dispatchText = "NO REPORT";
            Color dispatchCol = MUTED;
            if (model.PoliceInside)
            {
                dispatchText = "POLICE ON SITE";
                dispatchCol = RED;
            }
            else if (model.PoliceTime >= 0f)
            {
                int sec = Mathf.CeilToInt(model.PoliceTime);
                dispatchText = $"POLICE  {sec / 60:00}:{sec % 60:00}";
                dispatchCol = AMBER;
            }
            float midX = Mathf.Max(265f, Screen.width * 0.40f);
            Label(new Rect(midX, 10f, 210f, 18f), dispatchText, _small, dispatchCol);
            if (!string.IsNullOrEmpty(model.LatestDispatchSummary))
            {
                Label(new Rect(midX, 28f, 220f, 16f), model.LatestDispatchSummary, _mono, MUTED);
            }

            HeistMotionPrediction prediction = model.Search?.MotionPrediction;
            if (prediction != null && model.ShowWeights && Screen.width >= 780)
            {
                string speedLabel = prediction.ObservedSpeed is float speed ? $"{speed:0.0} m/s" : "UNKNOWN";
                Label(new Rect(midX, 46f, 230f, 16f), $"LAST SPEED {speedLabel}   ·   STOPPED {prediction.StoppedShare:P0}", _mapText, STOPPED_PLAYER);
            }

            // Right telemetry: Selected NPC status + Detection bar
            float right = Mathf.Max(480f, Screen.width - 250f);
            string topStatus = !string.IsNullOrEmpty(model.Result) ? model.Result : model.GuardStatus;
            Label(new Rect(right, 10f, 236f, 18f), topStatus, _mapText, TEXT);

            float detection = Mathf.Clamp01(model.Detection);
            Fill(new Rect(right, 33f, 132f, 5f), new Color(0.20f, 0.26f, 0.32f));
            Fill(new Rect(right, 33f, 132f * detection, 5f), model.Detected ? RED : HEAT);
            Label(new Rect(right + 138f, 27f, 92f, 16f), "DETECTION", _mapText, MUTED);

            string stealthTag = model.ObservationOnly ? "OBSERVING AI" : model.Detected ? "SPOTTED!" : model.Hidden ? "HIDDEN IN CLOSET" : model.SuspiciousGlance ? "BEING NOTICED..." : "OUT OF SIGHT";
            Color stealthCol = model.Detected ? RED : model.SuspiciousGlance ? AMBER : GREEN;
            Label(new Rect(right, 45f, 220f, 16f), stealthTag, _mapText, stealthCol);
        }

        private void DrawBottomBar(AIShowcase_model model)
        {
            int height = model.ShowcaseControls ? 74 : 56;
            Fill(new Rect(0f, Screen.height - height, Screen.width, height), PANEL);
            if (model.ShowcaseControls)
            {
                Label(new Rect(16f, Screen.height - 68f, Screen.width - 32f, 18f), "1 Integrated   2 Civilian   3 Evidence   4 Prediction   5 Police Sweep", _small, GREEN);
            }
            string controls = model.ObservationOnly
                ? "Enter Join as player   Space Pause   Shift+R Replay   R Next seed   F3 Overlay   Tab NPC"
                : "WASD Walk   Shift Run (loud)   E Interact   Q Decoy   Space Pause   Shift+R Replay   R Next seed   F3 Overlay   Tab NPC   P Police";
            Label(new Rect(16f, Screen.height - 49f, Screen.width - 32f, 18f), controls, _mapText, TEXT);
            Legend(16f, "Vision", VISION_SELECTED);
            Legend(96f, "Last seen", LAST_SEEN);
            Legend(196f, "Likelihood", HEAT);
            Legend(298f, "Moving ghost", PLAYER);
            Legend(420f, "Stopped ghost", STOPPED_PLAYER);
            Legend(546f, "Checked", CHECKED);
            if (Screen.width >= 780)
            {
                Legend(640f, "Target / Police CP", DESTINATION);
            }
        }

        private void Legend(float x, string label, Color color)
        {
            float y = Screen.height - 23f;
            Fill(new Rect(x, y + 4f, 8f, 8f), color);
            Label(new Rect(x + 12f, y, 135f, 18f), label, _mapText, MUTED);
        }

        private void DrawRoomsAndZones(AIShowcase_model model)
        {
            if (model.Topology != null)
            {
                IReadOnlyList<HeistSectionInfo> sections = model.Topology.Sections;
                for (int i = 0; i < sections.Count; i++)
                {
                    HeistSectionInfo sec = sections[i];
                    if (sec.IsCorridor)
                    {
                        continue;
                    }
                    Vector3 anchor = new(sec.Bounds.xMin + 0.65f, 0f, sec.Bounds.yMax - 0.62f);
                    Vector2 pt = ScreenPoint(model.Camera, anchor);
                    Label(new Rect(pt.x, pt.y - 8f, 128f, 18f), sec.DisplayLabel, _mapText, MUTED);
                    RoomSearchRecord room = model.ShowWeights && model.PoliceInside ? model.PoliceCoordinator?.GetRoom(sec.Id) : null;
                    if (room != null)
                    {
                        string progress = $" {room.TotalPoints - room.UncheckedPoints}/{room.TotalPoints}";
                        string state = room.Status switch
                        {
                            ROOM_SEARCH_STATUS.CLEARED => "CLEARED",
                            ROOM_SEARCH_STATUS.DEFERRED => "DEFERRED",
                            ROOM_SEARCH_STATUS.IN_PROGRESS => "SEARCHING",
                            _ => "UNSEARCHED"
                        };
                        Color statusColor = room.Status == ROOM_SEARCH_STATUS.CLEARED ? GREEN : room.Status == ROOM_SEARCH_STATUS.DEFERRED ? RED : CHECKED;
                        Label(new Rect(pt.x, pt.y + 6f, 128f, 16f), state + progress, _mono, statusColor);
                    }
                }
            }
            Vector2 exitPt = ScreenPoint(model.Camera, model.EntryPosition);
            Label(new Rect(exitPt.x - 16f, exitPt.y + 16f, 54f, 16f), "EXIT", _mapText, GREEN);
            Vector2 policePt = ScreenPoint(model.Camera, model.PoliceEntryPosition);
            Label(new Rect(policePt.x - 22f, policePt.y + 16f, 62f, 16f), "POLICE", _mapText, DESTINATION);
        }

        private void DrawPlayerContextPrompt(AIShowcase_model model)
        {
            if (string.IsNullOrEmpty(model.ContextPrompt) || !string.IsNullOrEmpty(model.Result))
            {
                return;
            }
            Vector2 pt = ScreenPoint(model.Camera, model.PlayerPosition);
            Rect box = new(pt.x - 75f, pt.y + 16f, 150f, model.ChannelProgress > 0f ? 28f : 19f);
            Fill(box, PANEL_CARD);
            Label(new Rect(box.x + 6f, box.y + 2f, box.width - 12f, 16f), model.ContextPrompt, _mono, GREEN);
            if (model.ChannelProgress > 0f)
            {
                Fill(new Rect(box.x + 6f, box.y + 20f, box.width - 12f, 4f), new Color(0.2f, 0.28f, 0.34f));
                Fill(new Rect(box.x + 6f, box.y + 20f, (box.width - 12f) * model.ChannelProgress, 4f), AMBER);
            }
        }

        private void DrawPoliceCheckPoints(AIShowcase_model model)
        {
            if (model.PoliceCoordinator == null)
            {
                return;
            }
            IReadOnlyList<RoomSearchRecord> rooms = model.PoliceCoordinator.Rooms;
            for (int r = 0; r < rooms.Count; r++)
            {
                RoomSearchRecord room = rooms[r];
                for (int c = 0; c < room.CheckPoints.Count; c++)
                {
                    RoomCheckPointState cp = room.CheckPoints[c];
                    Vector2 p = ScreenPoint(model.Camera, cp.Definition.Position);
                    Color col = cp.IsCleared ? GREEN : cp.IsBlocked ? RED : cp.Definition.RequiresInteraction ? STOPPED_PLAYER : new Color(0.95f, 0.82f, 0.32f, 0.72f);
                    float sz = cp.Definition.RequiresInteraction ? 8f : 5.5f;
                    Fill(new Rect(p.x - sz * 0.5f, p.y - sz * 0.5f, sz, sz), col);
                }
            }
        }

        private void DrawAllObserverSightCones(AIShowcase_model model)
        {
            if (model.Observers == null)
            {
                return;
            }
            for (int i = 0; i < model.Observers.Count; i++)
            {
                HeistObserver obs = model.Observers[i];
                if (obs.EyeTrans == null || obs.Config == null || obs.DisplayStatus == "SLEEP")
                {
                    continue;
                }
                Vector3 eye = obs.EyeTrans.position;
                Vector3 forward = obs.transform.forward;
                float range = obs.Config.SightRange;
                float angle = obs.Config.HorizontalSightAngle;
                for (int s = 0; s < SIGHT_EDGE_SCRATCH.Length; s++)
                {
                    float yaw = Mathf.Lerp(-angle * 0.5f, angle * 0.5f, s / (float)(SIGHT_EDGE_SCRATCH.Length - 1));
                    Vector3 dir = Quaternion.AngleAxis(yaw, Vector3.up) * forward;
                    float dist = Physics.Raycast(eye, dir, out RaycastHit hit, range, HeistMap.OBSTACLES, QueryTriggerInteraction.Ignore) ? hit.distance : range;
                    SIGHT_EDGE_SCRATCH[s] = eye + dir * dist;
                }

                bool isSelected = i == model.SelectedObserverIndex;
                Color coneCol = isSelected ? VISION_SELECTED : VISION;
                Vector2 eyePt = ScreenPoint(model.Camera, eye);
                Vector2 prev = ScreenPoint(model.Camera, SIGHT_EDGE_SCRATCH[0]);
                DrawLine(eyePt, prev, coneCol, 1f);
                for (int s = 1; s < SIGHT_EDGE_SCRATCH.Length; s++)
                {
                    Vector2 cur = ScreenPoint(model.Camera, SIGHT_EDGE_SCRATCH[s]);
                    DrawLine(prev, cur, coneCol, 1f);
                    prev = cur;
                }
                DrawLine(eyePt, prev, coneCol, 1f);
            }
        }

        private void DrawDebugActorTags(AIShowcase_model model)
        {
            if (model.Observers == null)
            {
                return;
            }
            for (int i = 0; i < model.Observers.Count; i++)
            {
                HeistObserver obs = model.Observers[i];
                bool isSelected = i == model.SelectedObserverIndex;
                Vector2 pt = ScreenPoint(model.Camera, obs.transform.position);
                string tag = $"{(isSelected ? "▶ " : "")}{obs.name}: {obs.DisplayStatus}";
                Fill(new Rect(pt.x + 11f, pt.y - 22f, 158f, 17f), PANEL_CARD);
                Label(new Rect(pt.x + 15f, pt.y - 21f, 152f, 16f), tag, _mono, isSelected ? GREEN : TEXT);
            }
        }

        private void DrawFairObservableCues(AIShowcase_model model)
        {
            if (model.Observers == null)
            {
                return;
            }
            for (int i = 0; i < model.Observers.Count; i++)
            {
                HeistObserver obs = model.Observers[i];
                string cue = GetFairObservableCue(obs);
                if (string.IsNullOrEmpty(cue))
                {
                    continue;
                }
                Vector2 pt = ScreenPoint(model.Camera, obs.transform.position);
                Color col = obs.Status == "CHASE" || cue.StartsWith("CALLING") ? RED : AMBER;
                Fill(new Rect(pt.x + 11f, pt.y - 22f, 108f, 17f), PANEL_CARD);
                Label(new Rect(pt.x + 15f, pt.y - 21f, 102f, 16f), cue, _mono, col);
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
            else if (obs.Role == HEIST_ROLE.CAMERA && sub.StartsWith("LOCKING"))
            {
                return "CCTV ALERT!";
            }
            return string.Empty;
        }

        private void DrawInspectorPanel(AIShowcase_model model)
        {
            if (model.Observers == null || model.Observers.Count == 0)
            {
                return;
            }
            int idx = Mathf.Clamp(model.SelectedObserverIndex, 0, model.Observers.Count - 1);
            HeistObserver obs = model.Observers[idx];
            IHeistRoleBrain brain = obs.RoleBrain;
            if (brain == null)
            {
                return;
            }

            Rect panel = new(14f, 74f, 322f, 232f);
            Fill(panel, PANEL_CARD);
            float x = panel.x + 10f;
            float y = panel.y + 7f;

            Label(new Rect(x, y, 302f, 17f), $"[Tab] NPC {idx + 1}/{model.Observers.Count}: {obs.name} ({brain.Role})", _mapText, GREEN);
            y += 18f;
            Label(new Rect(x, y, 302f, 15f), $"Alert: {brain.AlertStageLabel}   |   State: {brain.SubStatusLabel}", _mono, TEXT);
            y += 16f;

            HeistClue clue = brain.LatestClue;
            string clueLine = clue != null ? $"Last Clue: #{clue.ClueId} {clue.Label} ({Time.time - clue.OccurredTime:0.1}s)" : "Last Clue: (none)";
            Label(new Rect(x, y, 302f, 15f), clueLine, _mono, AMBER);
            y += 16f;
            Label(new Rect(x, y, 302f, 15f), brain.ExtraDebugLine, _mono, MUTED);
            y += 18f;

            UtilityDecisionGovernor gov = brain.DecisionGovernor;
            if (gov != null)
            {
                Label(new Rect(x, y, 302f, 15f), $"Utility Top 3 (Lock {gov.RemainingLockTime:0.2f}s, Streak {gov.ConsecutiveChallengerWins}/2):", _mapText, TEXT);
                y += 15f;
                if (gov.TopCandidates.Count == 0)
                {
                    Label(new Rect(x + 6f, y, 294f, 15f), "- (forced state / awaiting evaluation)", _mono, MUTED);
                    y += 15f;
                }
                else
                {
                    for (int i = 0; i < gov.TopCandidates.Count; i++)
                    {
                        UtilityCandidate c = gov.TopCandidates[i];
                        Label(new Rect(x + 6f, y, 296f, 15f), $"{i + 1}. [{c.Score:0.0}pt] {c.Summary} ({c.PathLength:0.1}m)", _mono, i == 0 ? GREEN : TEXT);
                        y += 15f;
                    }
                }
                if (gov.RejectedCandidates.Count > 0)
                {
                    y += 2f;
                    Label(new Rect(x, y, 302f, 14f), "Rejected:", _mapText, MUTED);
                    y += 14f;
                    for (int i = 0; i < Mathf.Min(2, gov.RejectedCandidates.Count); i++)
                    {
                        RejectedCandidateInfo rej = gov.RejectedCandidates[i];
                        Label(new Rect(x + 6f, y, 296f, 14f), $"x {rej.Summary}: {rej.Reason}", _mono, new Color(0.86f, 0.56f, 0.52f));
                        y += 14f;
                    }
                }
            }
        }

        private void DrawTransitionLogPanel(AIShowcase_model model)
        {
            if (model.DebugLogs == null || model.DebugLogs.Records.Count == 0)
            {
                return;
            }
            IReadOnlyList<StateTransitionRecord> records = model.DebugLogs.Records;
            int showCount = Mathf.Min(6, records.Count);
            float height = 22f + showCount * 14f;
            Rect box = new(Screen.width - 368f, Screen.height - (model.ShowcaseControls ? 82f : 64f) - height, 354f, height);
            Fill(box, PANEL_CARD);
            Label(new Rect(box.x + 8f, box.y + 4f, 338f, 15f), "State Transitions", _mapText, AMBER);
            float y = box.y + 19f;
            for (int i = records.Count - showCount; i < records.Count; i++)
            {
                StateTransitionRecord r = records[i];
                string cluePart = r.ClueId > 0 ? $" [#{r.ClueId}]" : string.Empty;
                Label(new Rect(box.x + 8f, y, 338f, 14f), $"[{r.Time:00.0}s] {r.ActorName}: {r.FromState}->{r.ToState}{cluePart} ({r.Reason})", _mono, TEXT);
                y += 14f;
            }
        }

        private void DrawResultModal(AIShowcase_model model)
        {
            if (string.IsNullOrEmpty(model.Result))
            {
                return;
            }
            float center = Screen.width * 0.5f;
            float top = Screen.height * 0.5f - 54f;
            Fill(new Rect(center - 165f, top, 330f, 108f), PANEL);
            Label(new Rect(center - 145f, top + 13f, 290f, 30f), model.Result, _heading, model.Result == "EXTRACTED" ? GREEN : RED);
            string detail = model.Result == "EXTRACTED" ? $"Recovered  ${model.LootValue}" : "Arrested! Loot and equipment are lost.";
            Label(new Rect(center - 145f, top + 45f, 290f, 20f), detail, _small, TEXT);
            string controls = model.ShowcaseControls ? "Shift+R  Replay   R  Next seed   1–5  Scenario" : "R  Next seed     Shift+R  Replay seed     T  Demo";
            Label(new Rect(center - 145f, top + 74f, 290f, 18f), controls, _mapText, MUTED);
        }

        private static void DrawWeights(AIShowcase_model model)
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

        private static void DrawGhosts(AIShowcase_model model)
        {
            HeistSearch search = model.Search;
            HeistMotionPrediction prediction = search.MotionPrediction;
            if (model.PeakWeight <= 0f)
            {
                return;
            }
            for (int i = 0; i < model.Ghosts.Count; i++)
            {
                int candidate = model.Ghosts[i];
                float strength = Mathf.Sqrt(Mathf.Clamp01(search.Weights[candidate] / model.PeakWeight));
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

        private void DrawMarker(Camera camera, Vector3 world, Color color, string caption)
        {
            Vector2 point = ScreenPoint(camera, world);
            Fill(new Rect(point.x - 8f, point.y - 1f, 16f, 2f), color);
            Fill(new Rect(point.x - 1f, point.y - 8f, 2f, 16f), color);
            float labelWidth = caption == "Last seen" ? 69f : 56f;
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
