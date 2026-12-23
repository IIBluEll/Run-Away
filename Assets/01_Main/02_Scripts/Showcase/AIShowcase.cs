using System.Collections.Generic;
using RunAway.AI;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.InputSystem;

namespace RunAway.Showcase
{
    internal enum AI_SHOWCASE_SCENARIO
    {
        NONE = 0,
        INTEGRATED = 1,
        CIVILIAN_REPORT = 2,
        GUARD_EVIDENCE = 3,
        PREDICTIVE_SEARCH = 4,
        POLICE_SWEEP = 5
    }

    [DisallowMultipleComponent]
    public class AIShowcase : MonoBehaviour, IPlayerVisibilityState
    {
        private const float DRAWER_OPEN_DURATION = 0.28f;
        private const float DRAWER_CLOSE_DURATION = 0.52f;

        [SerializeField] private ChaseAIConfig _guardConfig;
        [SerializeField] private int _initialSeed = 412;
        [SerializeField, Min(1f)] private float _policeDelay = 45f;
        [SerializeField] private bool _showcaseControls;

        private static readonly Color PLAYER_COLOR = new(0.31f, 0.90f, 0.78f);
        private static readonly Color GUARD_COLOR = new(1f, 0.44f, 0.32f);
        private static readonly Color CIVILIAN_COLOR = new(0.88f, 0.68f, 0.46f);
        private static readonly Color POLICE_COLOR = new(0.40f, 0.68f, 1f);
        private static readonly Color CAMERA_COLOR = new(0.72f, 0.58f, 0.94f);

        private readonly Dictionary<Color, Material> MATERIALS = new();
        private readonly AIShowcase_presenter PRESENTER = new();
        private readonly List<HeistObserver> OBSERVERS = new(6);
        private readonly List<GameObject> OBSERVER_MARKERS = new(6);
        private readonly List<CivilianAI> CIVILIANS = new(2);
        private readonly HeistDebugLogBuffer DEBUG_LOGS = new();
        private readonly PlayerFootsteps FOOTSTEPS = new();
        private readonly List<Vector3> DEMO_ROUTE = new();

        private Camera _camera;
        private HeistMap _map;
        private HeistSearchMap _searchMap;
        private PoliceDispatchSystem _dispatch;
        private PoliceTeamCoordinator _policeCoordinator;
        private CharacterController _playerController;
        private Transform _playerTrans;
        private Transform _targetTrans;
        private GameObject _playerVisualObj;

        private AIHidingSpot _activeHidingSpot;
        private Vector3 _hidingExitPosition;
        private EvidenceObject _channelingDrawer;
        private bool _channelTargetOpenState;
        private float _channelElapsed;
        private float _channelDuration;

        private int _nextActorId = 1;
        private int _selectedObserverIndex;
        private int _seed;
        private int _value;
        private int _totalAvailableValue;
        private int _demoWaypoint;
        private AI_SHOWCASE_SCENARIO _scenario = AI_SHOWCASE_SCENARIO.INTEGRATED;
        private float _demoStartTime;
        private float _resumeTimeScale = 1f;
        private string _result = string.Empty;
        private string _contextPrompt = string.Empty;
        private bool _demoEnabled;
        private bool _demoRouteStarted;
        private bool _paused;
        private bool _showOverlay = true;
        private bool _decoyReady = true;
        private bool _detected;
        private bool _suspiciousGlance;
        private bool _observationOnly;

        public bool IsFullyHidden => _activeHidingSpot != null;
        private Transform SightTarget => _observationOnly ? null : _targetTrans;

        protected void Start()
        {
            _camera = new GameObject("Top-down Camera").AddComponent<Camera>();
            _camera.transform.SetParent(transform, false);
            _camera.transform.SetPositionAndRotation(new Vector3(12f, 24f, 8f), Quaternion.Euler(90f, 0f, 0f));
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.backgroundColor = new Color(0.035f, 0.052f, 0.072f);
            _camera.orthographic = true;
            _camera.orthographicSize = 10.75f;
            _camera.nearClipPlane = 0.2f;
            _camera.farClipPlane = 40f;
            PRESENTER.Model.ShowcaseControls = _showcaseControls;

            if (_guardConfig == null)
            {
                PRESENTER.Model.Message = "Guard configuration is missing.";
                return;
            }
            StartOperation(_initialSeed, demoEnabled: false);
        }

        private void StartOperation(int seed, bool demoEnabled)
        {
            SetPaused(false);
            if (_map != null)
            {
                _map.Dispose();
                OBSERVERS.Clear();
                OBSERVER_MARKERS.Clear();
                CIVILIANS.Clear();
            }

            HeistIncidentIds.Reset();
            DEBUG_LOGS.Clear();
            _nextActorId = 1;
            _selectedObserverIndex = 0;
            _seed = seed;
            _value = 0;
            _totalAvailableValue = 0;
            _result = string.Empty;
            _contextPrompt = string.Empty;
            FOOTSTEPS.Reset();
            _decoyReady = true;
            _detected = false;
            _suspiciousGlance = false;
            _activeHidingSpot = null;
            _channelingDrawer = null;
            _channelElapsed = 0f;
            _demoEnabled = demoEnabled;
            _observationOnly = _scenario == AI_SHOWCASE_SCENARIO.GUARD_EVIDENCE || _scenario == AI_SHOWCASE_SCENARIO.POLICE_SWEEP;
            _demoRouteStarted = false;
            _demoWaypoint = 0;
            DEMO_ROUTE.Clear();
            _demoStartTime = Time.time;
            PRESENTER.Model.Message = string.Empty;
            PRESENTER.Model.ShowcaseControls = _showcaseControls;
            PRESENTER.Model.Scenario = _scenario;
            PRESENTER.Model.Camera = null;
            PRESENTER.Model.Search = null;
            PRESENTER.Model.Result = string.Empty;
            PRESENTER.Model.PlayerPresent = false;

            _map = new HeistMap(transform, seed, MATERIALS);
            _searchMap = new HeistSearchMap(_map.Topology, HeistMap.OBSTACLES);
            if (_searchMap.Points.Count == 0)
            {
                _dispatch = null;
                PRESENTER.Model.Message = "Could not create a walkable NavMesh. Press R to try the next seed.";
                return;
            }

            for (int i = 0; i < _map.EvidenceObjects.Count; i++)
            {
                _totalAvailableValue += _map.EvidenceObjects[i].LootValue;
            }

            _dispatch = new PoliceDispatchSystem(_policeDelay);
            _policeCoordinator = new PoliceTeamCoordinator(_map.Topology, _dispatch);

            GameObject playerObj = new("Player", typeof(CharacterController));
            playerObj.layer = 2;
            _playerTrans = playerObj.transform;
            _playerTrans.SetParent(_map.Root, false);
            Vector3 playerStart = demoEnabled ? _map.DemoPlayerStart : _map.EntryPosition;
            int civilianFacilityIndex = _map.InitialCivilianFacilityIndex;
            bool stagedCivilian = _scenario == AI_SHOWCASE_SCENARIO.CIVILIAN_REPORT && TryStageCivilian(out civilianFacilityIndex, out playerStart);
            Vector3 initialFacing = _map.CorridorHubPosition - playerStart;
            initialFacing.y = 0f;
            Quaternion playerRot = initialFacing.sqrMagnitude > 0.01f ? Quaternion.LookRotation(initialFacing) : Quaternion.LookRotation(Vector3.right);
            _playerTrans.SetPositionAndRotation(playerStart, playerRot);
            _playerController = playerObj.GetComponent<CharacterController>();
            _playerController.height = 1.45f;
            _playerController.radius = 0.34f;
            _playerController.center = Vector3.up * 0.725f;
            _playerController.stepOffset = 0.15f;
            _playerController.minMoveDistance = 0f;

            _targetTrans = new GameObject("Sight target").transform;
            _targetTrans.SetParent(_playerTrans, false);
            _targetTrans.localPosition = Vector3.up * 0.78f;
            _playerVisualObj = DrawActor(_playerTrans, PLAYER_COLOR, "Player");
            _playerController.enabled = !_observationOnly;
            _playerVisualObj.SetActive(!_observationOnly);

            switch (_scenario)
            {
                case AI_SHOWCASE_SCENARIO.CIVILIAN_REPORT:
                    if (_map.Facilities.Count > 0)
                    {
                        CivilianFacilitySpot facility = _map.Facilities[civilianFacilityIndex];
                        Vector3 civilianStart = stagedCivilian ? facility.StandPosition : _map.CivilianStart;
                        float civilianYaw = stagedCivilian ? Quaternion.LookRotation(facility.LookDirection).eulerAngles.y : 0f;
                        SpawnCivilian(civilianStart, civilianYaw, civilianFacilityIndex, CIVILIAN_PERSONALITY.REPORTER);
                    }
                    if (!stagedCivilian)
                    {
                        PRESENTER.Model.Message = "Approach the resident manually, or try another seed with R.";
                    }
                    break;
                case AI_SHOWCASE_SCENARIO.GUARD_EVIDENCE:
                    StartEvidenceScenario();
                    break;
                case AI_SHOWCASE_SCENARIO.PREDICTIVE_SEARCH:
                    BuildDemoRoute(playerStart);
                    SpawnGuard(_map.DemoGuardStart, _map.DemoGuardYaw, new[] { _map.DemoGuardStart });
                    break;
                case AI_SHOWCASE_SCENARIO.POLICE_SWEEP:
                    Vector3 reportedPosition = _map.CorridorHubPosition;
                    int sectionId = _map.Topology.SectionAt(reportedPosition);
                    _dispatch.ReportFromCivilian(0, reportedPosition, sectionId, Time.time, HeistIncidentIds.NextIncidentId());
                    DEBUG_LOGS.Record("SCENE", "NO REPORT", "DISPATCHED", 0, "Residents reported the central corridor");
                    break;
                default:
                    if (demoEnabled)
                    {
                        BuildDemoRoute(playerStart);
                    }
                    SpawnGuard(demoEnabled ? _map.DemoGuardStart : _map.GuardStart, demoEnabled ? _map.DemoGuardYaw : 0f, _map.PatrolPoints);
                    SpawnCivilian(_map.CivilianStart, 0f, civilianFacilityIndex, _map.SeededCivilianPersonality);
                    SpawnCamera(_map.CameraPosition, _map.CameraYaw);
                    break;
            }
            Physics.SyncTransforms();
            SyncHudModel();
        }

        private bool TryStageCivilian(out int facilityIndex, out Vector3 playerPosition)
        {
            facilityIndex = _map.InitialCivilianFacilityIndex;
            playerPosition = _map.EntryPosition;
            float maxDistance = Mathf.Min(4f, _guardConfig.SightRange * 0.75f);
            float minAlignment = Mathf.Cos(_guardConfig.HorizontalSightAngle * 0.35f * Mathf.Deg2Rad);
            for (int i = 0; i < _map.Facilities.Count; i++)
            {
                CivilianFacilitySpot facility = _map.Facilities[i];
                if (facility.ActivityKind == FACILITY_ACTIVITY_KIND.SLEEP)
                {
                    continue;
                }
                Vector3 stand = SampleSpawnPosition(facility.StandPosition);
                Vector3 eye = stand + Vector3.up * 0.78f;
                for (int j = 0; j < _searchMap.Points.Count; j++)
                {
                    Vector3 point = _searchMap.Points[j];
                    Vector3 offset = point - stand;
                    float distance = offset.magnitude;
                    if (_searchMap.GetPointSection(j) == facility.SectionId && distance >= 1.35f && distance <= maxDistance &&
                        Vector3.Dot(facility.LookDirection, offset / distance) > minAlignment &&
                        !Physics.Linecast(eye, point + Vector3.up * 0.78f, HeistMap.OBSTACLES, QueryTriggerInteraction.Ignore))
                    {
                        facilityIndex = i;
                        playerPosition = point;
                        return true;
                    }
                }
            }
            return false;
        }

        private void StartEvidenceScenario()
        {
            for (int i = 0; i < _map.EvidenceObjects.Count; i++)
            {
                EvidenceObject evidence = _map.EvidenceObjects[i];
                Vector3 stand = SampleSpawnPosition(evidence.InspectStandPosition);
                Vector3 facing = evidence.ObservePosition - stand;
                facing.y = 0f;
                if (evidence.Kind != EVIDENCE_OBJECT_KIND.DRAWER || evidence.CurrentOpen || facing.sqrMagnitude < 0.01f ||
                    Physics.Linecast(stand + Vector3.up * 0.78f, evidence.ObservePosition, HeistMap.OBSTACLES, QueryTriggerInteraction.Ignore))
                {
                    continue;
                }
                evidence.SetDrawerOpen(true);
                DEBUG_LOGS.Record("SCENE", "DRAWER CLOSED", "DRAWER OPEN", evidence.OpenIncidentId, evidence.Label);
                SpawnGuard(stand, Quaternion.LookRotation(facing).eulerAngles.y, _map.PatrolPoints);
                return;
            }
            PRESENTER.Model.Message = "No unobstructed drawer in this layout. Press R to try the next seed.";
            SpawnGuard(_map.GuardStart, 0f, _map.PatrolPoints);
        }

        private void BuildDemoRoute(Vector3 playerStart)
        {
            NavMeshPath path = new();
            Vector3 start = playerStart;
            for (int i = 0; i < _map.DemoRoute.Length; i++)
            {
                Vector3 destination = _map.DemoRoute[i];
                if (!NavMesh.CalculatePath(start, destination, NavMesh.AllAreas, path) || path.status != NavMeshPathStatus.PathComplete)
                {
                    break;
                }
                Vector3[] corners = path.corners;
                for (int j = 1; j < corners.Length; j++)
                {
                    DEMO_ROUTE.Add(corners[j]);
                }
                start = destination;
            }
            if (DEMO_ROUTE.Count == 0)
            {
                _demoEnabled = false;
                PRESENTER.Model.Message = "No demo route in this layout. Move with WASD or press R for the next seed.";
            }
        }

        private void SpawnGuard(Vector3 position, float yaw, Vector3[] patrol)
        {
            position = SampleSpawnPosition(position);
            int id = _nextActorId++;
            GameObject actorObj = CreateActorShell($"GUARD#{id}", position, yaw, GUARD_COLOR);
            GameObject markerObj = CreateLastSeenMarker();
            HeistObserver observer = actorObj.AddComponent<HeistObserver>();
            observer.SetupRoleBrain(HEIST_ROLE.GUARD, _guardConfig, SightTarget, HeistMap.OBSTACLES, (movement, perception, agent) => new GuardAI(id, _guardConfig, movement, perception, agent, _map.AIEnvironment, _searchMap, patrol, _dispatch, CIVILIANS, markerObj, OnCapturedActioned, DEBUG_LOGS));
            actorObj.SetActive(true);
            OBSERVERS.Add(observer);
            OBSERVER_MARKERS.Add(markerObj);
        }

        private void SpawnCivilian(Vector3 position, float yaw, int facilityIndex, CIVILIAN_PERSONALITY personality)
        {
            if (_map.Facilities.Count == 0)
            {
                return;
            }
            position = SampleSpawnPosition(position);
            int id = _nextActorId++;
            GameObject actorObj = CreateActorShell($"CIVILIAN#{id}", position, yaw, CIVILIAN_COLOR);
            HeistObserver observer = actorObj.AddComponent<HeistObserver>();
            observer.SetupRoleBrain(HEIST_ROLE.CIVILIAN, _guardConfig, SightTarget, HeistMap.OBSTACLES, (movement, perception, agent) =>
            {
                CivilianAI civ = new(id, actorObj, _guardConfig, movement, perception, agent, _map.AIEnvironment, _dispatch, DEBUG_LOGS, _seed, facilityIndex, personality, _map.SeededInitialRoutineHoldSeconds);
                CIVILIANS.Add(civ);
                return civ;
            });
            actorObj.SetActive(true);
            OBSERVERS.Add(observer);
            OBSERVER_MARKERS.Add(null);
        }

        private void SpawnCamera(Vector3 position, float yaw)
        {
            int id = _nextActorId++;
            GameObject actorObj = CreateActorShell($"CAMERA#{id}", position, yaw, CAMERA_COLOR);
            HeistObserver observer = actorObj.AddComponent<HeistObserver>();
            observer.SetupRoleBrain(HEIST_ROLE.CAMERA, _guardConfig, SightTarget, HeistMap.OBSTACLES, (_, _, _) => new SecurityCameraAI(id, actorObj.transform, yaw, _map.Topology, _dispatch, DEBUG_LOGS));
            actorObj.SetActive(true);
            OBSERVERS.Add(observer);
            OBSERVER_MARKERS.Add(null);
        }

        private void SpawnPoliceOfficer(Vector3 position, float yaw)
        {
            position = SampleSpawnPosition(position);
            int id = _nextActorId++;
            GameObject actorObj = CreateActorShell($"POLICE#{id}", position, yaw, POLICE_COLOR);
            GameObject markerObj = CreateLastSeenMarker();
            HeistObserver observer = actorObj.AddComponent<HeistObserver>();
            observer.SetupRoleBrain(HEIST_ROLE.POLICE, _guardConfig, SightTarget, HeistMap.OBSTACLES, (movement, perception, agent) => new PoliceAI(id, _guardConfig, movement, perception, agent, _map.AIEnvironment, _searchMap, _dispatch, _policeCoordinator, markerObj, OnCapturedActioned, DEBUG_LOGS));
            actorObj.SetActive(true);
            OBSERVERS.Add(observer);
            OBSERVER_MARKERS.Add(markerObj);
        }

        private static Vector3 SampleSpawnPosition(Vector3 position)
        {
            return NavMesh.SamplePosition(position, out NavMeshHit hit, 0.9f, NavMesh.AllAreas) ? hit.position : position;
        }

        private GameObject CreateActorShell(string actorName, Vector3 position, float yaw, Color color)
        {
            GameObject actorObj = new(actorName);
            actorObj.SetActive(false);
            Transform actorTrans = actorObj.transform;
            actorTrans.SetParent(_map.Root, false);
            actorTrans.SetPositionAndRotation(position, Quaternion.Euler(0f, yaw, 0f));
            DrawActor(actorTrans, color, actorName);
            return actorObj;
        }

        private GameObject CreateLastSeenMarker()
        {
            GameObject markerObj = _map.Cube("Last seen", Vector3.zero, new Vector3(0.6f, 0.06f, 0.6f), new Color(0.54f, 0.82f, 0.78f), _map.Root);
            markerObj.transform.localRotation = Quaternion.Euler(0f, 45f, 0f);
            markerObj.SetActive(false);
            return markerObj;
        }

        private GameObject DrawActor(Transform parentTrans, Color color, string label)
        {
            GameObject visualObj = new($"{label} Visual");
            visualObj.transform.SetParent(parentTrans, false);
            _map.Cube("Body", Vector3.up * 0.56f, new Vector3(0.66f, 0.19f, 0.68f), color, visualObj.transform);
            _map.Cube("Facing", new Vector3(0f, 0.58f, 0.44f), new Vector3(0.20f, 0.16f, 0.26f), color, visualObj.transform);
            return visualObj;
        }

        protected void Update()
        {
            _camera.orthographicSize = Mathf.Max(10.8f, 14.1f / _camera.aspect);
            if (_map == null)
            {
                return;
            }

            Keyboard keyboard = Keyboard.current;
            if (keyboard != null)
            {
                AI_SHOWCASE_SCENARIO requestedScenario = _showcaseControls ? ReadScenarioKey(keyboard) : AI_SHOWCASE_SCENARIO.NONE;
                if (requestedScenario != AI_SHOWCASE_SCENARIO.NONE)
                {
                    _scenario = requestedScenario;
                    StartOperation(_seed, demoEnabled: _scenario == AI_SHOWCASE_SCENARIO.PREDICTIVE_SEARCH);
                    return;
                }
                if (keyboard.rKey.wasPressedThisFrame)
                {
                    bool sameSeed = keyboard.leftShiftKey.isPressed || keyboard.rightShiftKey.isPressed;
                    StartOperation(sameSeed ? _seed : unchecked(_seed + 1), demoEnabled: _scenario == AI_SHOWCASE_SCENARIO.PREDICTIVE_SEARCH);
                    return;
                }
                if (keyboard.tKey.wasPressedThisFrame)
                {
                    if (_showcaseControls)
                    {
                        _scenario = AI_SHOWCASE_SCENARIO.PREDICTIVE_SEARCH;
                    }
                    StartOperation(_seed, demoEnabled: true);
                    return;
                }
                if (keyboard.spaceKey.wasPressedThisFrame)
                {
                    SetPaused(!_paused);
                }
                if (keyboard.f3Key.wasPressedThisFrame)
                {
                    _showOverlay = !_showOverlay;
                }
                if (keyboard.tabKey.wasPressedThisFrame && OBSERVERS.Count > 0)
                {
                    _selectedObserverIndex = (_selectedObserverIndex + 1) % OBSERVERS.Count;
                }
                if (keyboard.enterKey.wasPressedThisFrame && _observationOnly && _dispatch != null)
                {
                    _observationOnly = false;
                    _playerController.enabled = true;
                    _playerVisualObj.SetActive(true);
                    for (int i = 0; i < OBSERVERS.Count; i++)
                    {
                        OBSERVERS[i].SetTarget(_targetTrans);
                    }
                }
                if (keyboard.pKey.wasPressedThisFrame && !_observationOnly && string.IsNullOrEmpty(_result) && _dispatch != null && _dispatch.State != DISPATCH_STATE.ON_SITE)
                {
                    if (_dispatch.State == DISPATCH_STATE.NONE)
                    {
                        Vector3 reportPosition = _map.CorridorHubPosition;
                        int reportSection = _map.Topology.SectionAt(reportPosition);
                        _dispatch.ReportFromGuard(0, reportPosition, Vector3.zero, reportSection, Time.time, false, HeistIncidentIds.NextIncidentId());
                    }
                    _dispatch.MarkPoliceArrived();
                    SpawnPoliceOfficer(_map.PoliceEntryPosition, _map.PoliceEntryYaw);
                    DEBUG_LOGS.Record("SYSTEM", "DISPATCH", "ON_SITE", 0, "Summoned Police immediately (P)");
                }
            }

            if (_dispatch == null)
            {
                return;
            }
            if (!_paused && string.IsNullOrEmpty(_result))
            {
                if (!_observationOnly)
                {
                    UpdatePlayer(keyboard, Time.deltaTime);
                }

                if (string.IsNullOrEmpty(_result) && _dispatch.ShouldSpawnPolice(Time.time))
                {
                    _dispatch.MarkPoliceArrived();
                    SpawnPoliceOfficer(_map.PoliceEntryPosition, _map.PoliceEntryYaw);
                    DEBUG_LOGS.Record("SYSTEM", "DISPATCHED", "ON_SITE", 0, "Police arrived at entry");
                }

                _detected = false;
                _suspiciousGlance = false;
                for (int i = 0; i < OBSERVERS.Count && string.IsNullOrEmpty(_result); i++)
                {
                    HeistObserver obs = OBSERVERS[i];
                    obs.Tick(Time.deltaTime);
                    if (obs.Observation.HasLineOfSight)
                    {
                        _detected |= obs.Observation.State == CHASE_AI_VISUAL_STATE.CONFIRMED;
                        _suspiciousGlance |= obs.Observation.State == CHASE_AI_VISUAL_STATE.SUSPICIOUS && obs.Observation.DetectionRatio >= 0.25f;
                    }
                }
            }

            SyncHudModel();
        }

        private static AI_SHOWCASE_SCENARIO ReadScenarioKey(Keyboard keyboard)
        {
            if (keyboard.digit1Key.wasPressedThisFrame)
            {
                return AI_SHOWCASE_SCENARIO.INTEGRATED;
            }
            if (keyboard.digit2Key.wasPressedThisFrame)
            {
                return AI_SHOWCASE_SCENARIO.CIVILIAN_REPORT;
            }
            if (keyboard.digit3Key.wasPressedThisFrame)
            {
                return AI_SHOWCASE_SCENARIO.GUARD_EVIDENCE;
            }
            if (keyboard.digit4Key.wasPressedThisFrame)
            {
                return AI_SHOWCASE_SCENARIO.PREDICTIVE_SEARCH;
            }
            if (keyboard.digit5Key.wasPressedThisFrame)
            {
                return AI_SHOWCASE_SCENARIO.POLICE_SWEEP;
            }
            return AI_SHOWCASE_SCENARIO.NONE;
        }

        private void SyncHudModel()
        {
            if (_selectedObserverIndex >= OBSERVERS.Count)
            {
                _selectedObserverIndex = 0;
            }
            HeistObserver selected = OBSERVERS.Count > 0 ? OBSERVERS[_selectedObserverIndex] : null;
            GameObject selectedMarkerObj = _selectedObserverIndex < OBSERVER_MARKERS.Count ? OBSERVER_MARKERS[_selectedObserverIndex] : null;

            HeistSearch displaySearch = selected?.ActiveSearch;
            GameObject searchMarkerObj = selectedMarkerObj;
            HeistObserver searchOwner = selected;
            if (displaySearch == null)
            {
                for (int i = 0; i < OBSERVERS.Count; i++)
                {
                    if (OBSERVERS[i].ActiveSearch != null)
                    {
                        displaySearch = OBSERVERS[i].ActiveSearch;
                        searchOwner = OBSERVERS[i];
                        searchMarkerObj = i < OBSERVER_MARKERS.Count ? OBSERVER_MARKERS[i] : null;
                        break;
                    }
                }
            }

            AIShowcase_model model = PRESENTER.Model;
            model.Camera = _camera;
            model.Topology = _map.Topology;
            model.LayoutSummary = _map.LayoutSummary;
            model.UnreachableRoomCount = _map.UnreachableRoomCount;
            model.EntryPosition = _map.EntryPosition;
            model.PoliceEntryPosition = _map.PoliceEntryPosition;
            model.Observers = OBSERVERS;
            model.SelectedObserverIndex = _selectedObserverIndex;
            model.PoliceCoordinator = _policeCoordinator;
            model.DebugLogs = DEBUG_LOGS;
            model.Search = displaySearch;
            model.Seed = _seed;
            model.LootValue = _value;
            model.TotalAvailableLoot = _totalAvailableValue;
            model.DecoyReady = _decoyReady;
            model.Hidden = IsFullyHidden;
            model.PlayerPresent = !_observationOnly;
            model.ObservationOnly = _observationOnly;
            model.Detected = _detected;
            model.SuspiciousGlance = _suspiciousGlance;
            model.PoliceInside = _dispatch.State == DISPATCH_STATE.ON_SITE;
            model.PoliceTime = _dispatch.RemainingArrivalTime;
            model.LatestDispatchSummary = _dispatch.LatestSourceSummary;
            model.PlayerPosition = _playerTrans.position;
            model.PlayerDirection = _playerTrans.forward;
            model.ContextPrompt = _contextPrompt;
            model.ChannelProgress = _channelingDrawer != null && _channelDuration > 0f ? Mathf.Clamp01(_channelElapsed / _channelDuration) : 0f;
            model.GuardStatus = selected != null ? $"{selected.name}: {selected.DisplayStatus}" : "NONE";
            model.Detection = selected?.Observation.DetectionRatio ?? 0f;
            model.ShowWeights = _showOverlay;
            model.Automatic = _demoEnabled;
            model.Paused = _paused;
            model.Result = _result;
            model.LastSeen = searchMarkerObj != null && searchMarkerObj.activeSelf ? searchMarkerObj.transform.position : null;
            NavMeshAgent ownerAgent = (searchOwner ?? selected)?.Agent;
            model.Destination = ownerAgent != null && ownerAgent.isOnNavMesh && (ownerAgent.hasPath || ownerAgent.pathPending) ? ownerAgent.destination : null;
            model.UpdateGhosts();
        }

        private void UpdatePlayer(Keyboard keyboard, float deltaTime)
        {
            if (_activeHidingSpot != null)
            {
                _contextPrompt = "[E] Exit Closet";
                if (keyboard != null && keyboard.eKey.wasPressedThisFrame)
                {
                    ExitCloset();
                }
                return;
            }

            Vector3 direction = Vector3.zero;
            bool sprint = false;
            bool scriptedMovement = false;
            if (keyboard != null)
            {
                direction = new Vector3((keyboard.dKey.isPressed ? 1f : 0f) - (keyboard.aKey.isPressed ? 1f : 0f), 0f, (keyboard.wKey.isPressed ? 1f : 0f) - (keyboard.sKey.isPressed ? 1f : 0f));
                sprint = keyboard.leftShiftKey.isPressed || keyboard.rightShiftKey.isPressed;
            }

            float speed = sprint ? 5.35f : 3.20f;
            if (direction.sqrMagnitude > 0f)
            {
                _demoEnabled = false;
                if (_channelingDrawer != null)
                {
                    _channelingDrawer = null;
                    _channelElapsed = 0f;
                }
            }
            else if (_demoEnabled && _demoWaypoint < DEMO_ROUTE.Count)
            {
                bool guardChasing = OBSERVERS.Count > 0 && OBSERVERS[0].Status == nameof(GUARD_STATE.CHASE);
                _demoRouteStarted |= guardChasing || Time.time >= _demoStartTime + 1.55f;
                if (_demoRouteStarted)
                {
                    direction = DEMO_ROUTE[_demoWaypoint] - _playerTrans.position;
                    direction.y = 0f;
                    sprint = true;
                    scriptedMovement = _scenario == AI_SHOWCASE_SCENARIO.PREDICTIVE_SEARCH;
                    speed = Mathf.Min(5.35f, direction.magnitude / Mathf.Max(deltaTime, 0.0001f));
                    if (direction.sqrMagnitude < 0.02f)
                    {
                        _demoWaypoint++;
                    }
                }
            }

            Vector3 before = _playerTrans.position;
            _playerController.Move((direction.normalized * speed + Vector3.down * 3.5f) * deltaTime);
            if (direction.sqrMagnitude > 0.001f)
            {
                _playerTrans.rotation = Quaternion.LookRotation(direction);
            }
            if (!scriptedMovement)
            {
                FOOTSTEPS.Tick(_playerTrans.gameObject, before, sprint);
            }

            if (_channelingDrawer != null)
            {
                if (!InReach(_channelingDrawer.ObservePosition, 1.55f, ignoreShelfOccluder: true))
                {
                    _channelingDrawer = null;
                    _channelElapsed = 0f;
                }
                else
                {
                    _channelElapsed += deltaTime;
                    _contextPrompt = _channelTargetOpenState ? "Opening drawer..." : "Closing drawer...";
                    if (_channelElapsed >= _channelDuration)
                    {
                        _channelingDrawer.SetDrawerOpen(_channelTargetOpenState, byResident: false);
                        _channelingDrawer = null;
                        _channelElapsed = 0f;
                    }
                    return;
                }
            }

            bool interactPressed = keyboard != null && keyboard.eKey.wasPressedThisFrame;
            RefreshContextPromptAndInteract(interactPressed);

            if (_decoyReady && keyboard != null && keyboard.qKey.wasPressedThisFrame)
            {
                Vector3 origin = _playerTrans.position + Vector3.up * 0.7f;
                Vector3 forward = _playerTrans.forward;
                float distance = Physics.Raycast(origin, forward, out RaycastHit hit, 4f, HeistMap.OBSTACLES, QueryTriggerInteraction.Ignore) ? Mathf.Max(0f, hit.distance - 0.45f) : 4f;
                if (distance >= 0.6f)
                {
                    NoiseProvider.Emit(new NoiseData(_playerTrans.position + forward * distance, 8.7f, 1f, NOISE_TYPE.DECOY, Time.time, _playerTrans.gameObject));
                    _decoyReady = false;
                }
            }
        }

        private void RefreshContextPromptAndInteract(bool interactPressed)
        {
            _contextPrompt = string.Empty;
            if (_value > 0 && InReach(_map.EntryPosition, 1.35f))
            {
                _contextPrompt = $"[E] Extract (${_value})";
                if (interactPressed)
                {
                    Finish("EXTRACTED");
                }
                return;
            }

            EvidenceObject bestEvidence = null;
            float bestDistSq = float.PositiveInfinity;
            for (int i = 0; i < _map.EvidenceObjects.Count; i++)
            {
                EvidenceObject ev = _map.EvidenceObjects[i];
                if (ev.Kind == EVIDENCE_OBJECT_KIND.VALUABLE_DISPLAY && !ev.CanPlayerTakeLoot)
                {
                    continue;
                }
                if (!InReach(ev.ObservePosition, 1.45f, ignoreShelfOccluder: true))
                {
                    continue;
                }
                float dSq = PlanarDistanceSq(_playerTrans.position, ev.ObservePosition);
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestEvidence = ev;
                }
            }

            AIHidingSpot bestCloset = null;
            for (int i = 0; i < _map.HidingSpots.Count; i++)
            {
                AIHidingSpot spot = _map.HidingSpots[i];
                if (!InReach(spot.InspectionPosition, 1.35f, ignoreShelfOccluder: true))
                {
                    continue;
                }
                float dSq = PlanarDistanceSq(_playerTrans.position, spot.InspectionPosition);
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestCloset = spot;
                    bestEvidence = null;
                }
            }

            if (bestCloset != null)
            {
                _contextPrompt = "[E] Hide in Closet";
                if (interactPressed)
                {
                    EnterCloset(bestCloset);
                }
                return;
            }

            if (bestEvidence != null)
            {
                if (bestEvidence.CanPlayerTakeLoot)
                {
                    _contextPrompt = $"[E] Take Loot (${bestEvidence.LootValue})";
                    if (interactPressed)
                    {
                        _value += bestEvidence.TakeLoot();
                    }
                    return;
                }
                if (bestEvidence.Kind == EVIDENCE_OBJECT_KIND.DRAWER)
                {
                    _contextPrompt = bestEvidence.CurrentOpen ? "[E] Close Drawer (0.5s)" : "[E] Open Drawer";
                    if (interactPressed)
                    {
                        _channelingDrawer = bestEvidence;
                        _channelTargetOpenState = !bestEvidence.CurrentOpen;
                        _channelDuration = _channelTargetOpenState ? DRAWER_OPEN_DURATION : DRAWER_CLOSE_DURATION;
                        _channelElapsed = 0f;
                    }
                }
            }
        }

        private void EnterCloset(AIHidingSpot spot)
        {
            for (int i = 0; i < OBSERVERS.Count; i++)
            {
                OBSERVERS[i].NotifyWitnessedTargetHide(spot);
            }
            NoiseProvider.Emit(new NoiseData(spot.InspectionPosition, 3.2f, 0.45f, NOISE_TYPE.DOOR, Time.time, _playerTrans.gameObject));
            _demoEnabled = false;
            _hidingExitPosition = _playerTrans.position;
            _activeHidingSpot = spot;
            _playerController.enabled = false;
            _playerTrans.position = spot.transform.position + Vector3.up * 0.1f;
            if (_playerVisualObj != null)
            {
                _playerVisualObj.SetActive(false);
            }
        }

        private void ExitCloset()
        {
            _activeHidingSpot = null;
            _playerTrans.position = _hidingExitPosition;
            _playerController.enabled = true;
            if (_playerVisualObj != null)
            {
                _playerVisualObj.SetActive(true);
            }
        }

        private static float PlanarDistanceSq(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x;
            float dz = a.z - b.z;
            return dx * dx + dz * dz;
        }

        private bool InReach(Vector3 position, float radius, bool ignoreShelfOccluder = false)
        {
            Vector3 offset = position - _playerTrans.position;
            offset.y = 0f;
            if (offset.sqrMagnitude > radius * radius)
            {
                return false;
            }
            float checkDist = ignoreShelfOccluder ? Mathf.Max(0f, offset.magnitude - 0.55f) : offset.magnitude;
            return checkDist <= 0.05f || !Physics.Raycast(_playerTrans.position + Vector3.up * 0.7f, offset.normalized, checkDist, HeistMap.OBSTACLES, QueryTriggerInteraction.Ignore);
        }

        private void SetPaused(bool paused)
        {
            if (_paused == paused)
            {
                return;
            }
            _paused = paused;
            if (paused)
            {
                _resumeTimeScale = Time.timeScale;
                Time.timeScale = 0f;
            }
            else
            {
                Time.timeScale = _resumeTimeScale;
            }
        }

        private void OnCapturedActioned()
        {
            if (_activeHidingSpot != null)
            {
                ExitCloset();
            }
            _value = 0;
            _decoyReady = false;
            Finish("CAUGHT");
        }

        private void Finish(string result)
        {
            _result = result;
            _channelingDrawer = null;
            for (int i = 0; i < OBSERVERS.Count; i++)
            {
                NavMeshAgent agent = OBSERVERS[i].Agent;
                if (agent != null && agent.isOnNavMesh)
                {
                    agent.isStopped = true;
                }
            }
        }

        protected void OnGUI()
        {
            PRESENTER.Draw();
        }

        protected void OnDisable()
        {
            SetPaused(false);
        }

        protected void OnDestroy()
        {
            if (_map != null)
            {
                _map.Dispose();
            }
            foreach (Material material in MATERIALS.Values)
            {
                Destroy(material);
            }
        }
    }
}
