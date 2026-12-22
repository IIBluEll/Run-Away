using System.Collections.Generic;
using HideSeek.AI;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.InputSystem;

namespace RunAway.Prototype
{
    public sealed class HeistPrototype : MonoBehaviour, IPlayerVisibilityState
    {
        private const float DRAWER_OPEN_DURATION = 0.28f;
        private const float DRAWER_CLOSE_DURATION = 0.52f;

        [SerializeField] private ChaseAIConfig _guardConfig;
        [SerializeField] private int _initialSeed = 412;
        [SerializeField, Min(1f)] private float _policeDelay = 45f;

        private static readonly Color PLAYER_COLOR = new(0.38f, 0.87f, 0.74f);
        private static readonly Color GUARD_COLOR = new(0.99f, 0.40f, 0.29f);
        private static readonly Color CIVILIAN_COLOR = new(0.88f, 0.68f, 0.46f);
        private static readonly Color POLICE_COLOR = new(0.40f, 0.68f, 1f);
        private static readonly Color CAMERA_COLOR = new(0.72f, 0.58f, 0.94f);

        private readonly Dictionary<Color, Material> MATERIALS = new();
        private readonly List<HeistObserver> OBSERVERS = new(6);
        private readonly List<CivilianAI> CIVILIANS = new(2);
        private readonly List<GuardAI> GUARDS = new(2);
        private readonly HeistDebugLogBuffer DEBUG_LOGS = new();

        private HeistMap _map;
        private HeistSearchMap _searchMap;
        private PoliceDispatchSystem _dispatch;
        private PoliceTeamCoordinator _policeCoordinator;
        private Camera _camera;
        private CharacterController _controller;
        private Transform _targetTrans;
        private Transform _playerTrans;
        private GameObject _playerVisualRoot;
        private HeistHud_presenter _hud;

        private AIHidingSpot _activeHidingSpot;
        private Vector3 _hidingExitPosition;
        private EvidenceObject _channelingDrawer;
        private bool _channelTargetOpenState;
        private float _channelElapsed;
        private float _channelDuration;

        private int _nextActorId = 1;
        private int _selectedDebugObserverIndex;
        private int _seed;
        private int _value;
        private int _totalAvailableValue;
        private float _nextFootstep;
        private string _result;
        private string _contextPrompt = string.Empty;
        private bool _detected;
        private bool _suspiciousGlance;
        private bool _decoyReady;
        private bool _debug;

        public bool IsFullyHidden => _activeHidingSpot != null;

        private void Start()
        {
            _camera = new GameObject("Top-down Camera").AddComponent<Camera>();
            _camera.transform.SetParent(transform, false);
            _camera.transform.SetPositionAndRotation(new Vector3(12f, 24f, 8f), Quaternion.Euler(90f, 0f, 0f));
            _camera.orthographic = true;
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.backgroundColor = new Color(0.041f, 0.062f, 0.09f);
            _camera.nearClipPlane = 0.2f;
            _camera.farClipPlane = 40f;
            _hud = new HeistHud_presenter();
            StartOperation(_initialSeed);
        }

        private void StartOperation(int seed)
        {
            if (_map != null)
            {
                _map.Dispose();
                OBSERVERS.Clear();
                CIVILIANS.Clear();
                GUARDS.Clear();
            }

            HeistIncidentIds.Reset();
            DEBUG_LOGS.Clear();
            _nextActorId = 1;
            _selectedDebugObserverIndex = 0;
            _seed = seed;
            _value = 0;
            _totalAvailableValue = 0;
            _result = string.Empty;
            _contextPrompt = string.Empty;
            _nextFootstep = 0f;
            _detected = false;
            _suspiciousGlance = false;
            _decoyReady = true;
            _activeHidingSpot = null;
            _channelingDrawer = null;
            _channelElapsed = 0f;

            if (_guardConfig == null)
            {
                _result = "Guard configuration is missing.";
                return;
            }

            _map = new HeistMap(transform, seed, MATERIALS);
            _searchMap = new HeistSearchMap(_map.Topology);
            if (_searchMap.Points.Count == 0)
            {
                _result = "No walkable NavMesh was generated.";
                return;
            }

            for (int i = 0; i < _map.EvidenceObjects.Count; i++)
            {
                _totalAvailableValue += _map.EvidenceObjects[i].LootValue;
            }

            _dispatch = new PoliceDispatchSystem(_policeDelay);
            _policeCoordinator = new PoliceTeamCoordinator(_map.Topology, _dispatch);

            GameObject playerObj = new("Player", typeof(CharacterController));
            _playerTrans = playerObj.transform;
            _playerTrans.SetParent(_map.Root, false);
            _playerTrans.position = _map.EntryPosition;
            playerObj.layer = 2;
            _controller = playerObj.GetComponent<CharacterController>();
            _controller.height = 1.45f;
            _controller.radius = 0.34f;
            _controller.center = new Vector3(0f, 0.725f, 0f);
            _controller.minMoveDistance = 0f;
            _controller.stepOffset = 0.15f;
            _targetTrans = new GameObject("Player sight target").transform;
            _targetTrans.SetParent(_playerTrans, false);
            _targetTrans.localPosition = Vector3.up * 0.78f;
            _playerVisualRoot = DrawActor(_playerTrans, PLAYER_COLOR, "Player silhouette");

            SpawnCivilian(_map.CivilianStart);
            SpawnGuard(_map.GuardStart, _map.PatrolPoints);
            SpawnCamera(_map.CameraPosition, _map.CameraYaw);
            Physics.SyncTransforms();
        }

        private void SpawnCivilian(Vector3 position)
        {
            position = SampleSpawnPosition(position);
            int id = _nextActorId++;
            GameObject actorObj = CreateActorShell($"CIVILIAN#{id}", position, 0f, CIVILIAN_COLOR);
            HeistObserver observer = actorObj.AddComponent<HeistObserver>();
            observer.SetupRoleBrain(HEIST_ROLE.CIVILIAN, _guardConfig, _targetTrans, (movement, perception, agent) =>
            {
                CivilianAI civ = new(
                    id,
                    actorObj,
                    _guardConfig,
                    movement,
                    perception,
                    agent,
                    _map,
                    _dispatch,
                    DEBUG_LOGS,
                    _seed,
                    OnCivilianScreamed);
                CIVILIANS.Add(civ);
                return civ;
            });
            actorObj.SetActive(true);
            OBSERVERS.Add(observer);
        }

        private void SpawnGuard(Vector3 position, Vector3[] patrol)
        {
            position = SampleSpawnPosition(position);
            int id = _nextActorId++;
            GameObject actorObj = CreateActorShell($"GUARD#{id}", position, 0f, GUARD_COLOR);
            GameObject markerObj = CreateLastSeenMarker();
            HeistObserver observer = actorObj.AddComponent<HeistObserver>();
            observer.SetupRoleBrain(HEIST_ROLE.GUARD, _guardConfig, _targetTrans, (movement, perception, agent) =>
            {
                GuardAI guard = new(
                    id,
                    _guardConfig,
                    movement,
                    perception,
                    agent,
                    _map,
                    _searchMap,
                    patrol,
                    _dispatch,
                    CIVILIANS,
                    markerObj,
                    OnCapturedActioned,
                    DEBUG_LOGS);
                GUARDS.Add(guard);
                return guard;
            });
            actorObj.SetActive(true);
            OBSERVERS.Add(observer);
        }

        private void SpawnCamera(Vector3 position, float yaw)
        {
            int id = _nextActorId++;
            GameObject actorObj = CreateActorShell($"CAMERA#{id}", position, yaw, CAMERA_COLOR);
            HeistObserver observer = actorObj.AddComponent<HeistObserver>();
            observer.SetupRoleBrain(HEIST_ROLE.CAMERA, _guardConfig, _targetTrans, (_, _, _) =>
                new SecurityCameraAI(id, actorObj.transform, yaw, _map.Topology, _dispatch, DEBUG_LOGS));
            actorObj.SetActive(true);
            OBSERVERS.Add(observer);
        }

        private void SpawnPoliceOfficer(Vector3 position, float yaw)
        {
            position = SampleSpawnPosition(position);
            int id = _nextActorId++;
            GameObject actorObj = CreateActorShell($"POLICE#{id}", position, yaw, POLICE_COLOR);
            GameObject markerObj = CreateLastSeenMarker();
            HeistObserver observer = actorObj.AddComponent<HeistObserver>();
            observer.SetupRoleBrain(HEIST_ROLE.POLICE, _guardConfig, _targetTrans, (movement, perception, agent) =>
                new PoliceAI(
                    id,
                    _guardConfig,
                    movement,
                    perception,
                    agent,
                    _map,
                    _searchMap,
                    _dispatch,
                    _policeCoordinator,
                    markerObj,
                    OnCapturedActioned,
                    DEBUG_LOGS));
            actorObj.SetActive(true);
            OBSERVERS.Add(observer);
        }

        private Vector3 SampleSpawnPosition(Vector3 position)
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
            GameObject markerObj = _map.Cube("Last seen", Vector3.zero, new Vector3(0.62f, 0.06f, 0.62f), new Color(0.29f, 0.56f, 0.53f), _map.Root);
            markerObj.transform.rotation = Quaternion.Euler(0f, 45f, 0f);
            markerObj.SetActive(false);
            return markerObj;
        }

        private GameObject DrawActor(Transform actorTrans, Color color, string label)
        {
            GameObject root = new($"{label} Visual");
            root.transform.SetParent(actorTrans, false);
            _map.Cube(label, new Vector3(0f, 0.56f, 0f), new Vector3(0.66f, 0.17f, 0.68f), color, root.transform);
            _map.Cube("Facing", new Vector3(0f, 0.58f, 0.46f), new Vector3(0.20f, 0.16f, 0.29f), color, root.transform);
            return root;
        }

        private void OnCivilianScreamed(int civilianId, Vector3 screamPos, int sectionId, int incidentId)
        {
            for (int i = 0; i < GUARDS.Count; i++)
            {
                GUARDS[i].NotifyCivilianScream(civilianId, screamPos, sectionId, incidentId);
            }
        }

        private void Update()
        {
            _camera.orthographicSize = Mathf.Max(10.75f, 14.3f / _camera.aspect);
            Keyboard keyboard = Keyboard.current;
            if (keyboard != null)
            {
                if (keyboard.f3Key.wasPressedThisFrame)
                {
                    _debug = !_debug;
                }
                if (keyboard.tabKey.wasPressedThisFrame && OBSERVERS.Count > 0)
                {
                    _selectedDebugObserverIndex = (_selectedDebugObserverIndex + 1) % OBSERVERS.Count;
                }
                if (_debug && keyboard.pKey.wasPressedThisFrame && _dispatch != null && _dispatch.State == DISPATCH_STATE.DISPATCHED)
                {
                    _dispatch.MarkPoliceArrived();
                    SpawnPoliceOfficer(_map.PoliceEntryPosition, _map.PoliceEntryYaw);
                    DEBUG_LOGS.Record("SYSTEM", "DISPATCHED", "ON_SITE", 0, "Debug fast-spawned Police");
                }
                if (keyboard.rKey.wasPressedThisFrame)
                {
                    bool sameSeed = keyboard.leftShiftKey.isPressed || keyboard.rightShiftKey.isPressed;
                    StartOperation(sameSeed ? _seed : unchecked(_seed + 1));
                    return;
                }
                if (string.IsNullOrEmpty(_result))
                {
                    UpdatePlayer(keyboard, Time.deltaTime);
                }
            }

            if (string.IsNullOrEmpty(_result) && _dispatch != null)
            {
                if (_dispatch.ShouldSpawnPolice(Time.time))
                {
                    _dispatch.MarkPoliceArrived();
                    SpawnPoliceOfficer(_map.PoliceEntryPosition, _map.PoliceEntryYaw);
                    DEBUG_LOGS.Record("SYSTEM", "DISPATCHED", "ON_SITE", 0, "Police arrived at entry");
                }

                _detected = false;
                _suspiciousGlance = false;
                for (int i = 0; i < OBSERVERS.Count; i++)
                {
                    HeistObserver observer = OBSERVERS[i];
                    observer.Tick(Time.deltaTime);
                    if (observer.Observation.HasLineOfSight)
                    {
                        _detected |= observer.Observation.State == CHASE_AI_VISUAL_STATE.CONFIRMED;
                        _suspiciousGlance |= observer.Observation.State == CHASE_AI_VISUAL_STATE.SUSPICIOUS && observer.Observation.DetectionRatio >= 0.25f;
                    }
                    if (!string.IsNullOrEmpty(_result))
                    {
                        break;
                    }
                }
            }

            if (_selectedDebugObserverIndex >= OBSERVERS.Count)
            {
                _selectedDebugObserverIndex = 0;
            }

            HeistHud_model hudModel = _hud.Model;
            hudModel.Seed = _seed;
            hudModel.Value = _value;
            hudModel.TotalAvailableValue = _totalAvailableValue;
            hudModel.DecoyReady = _decoyReady;
            hudModel.Debug = _debug;
            hudModel.Hidden = IsFullyHidden;
            hudModel.Detected = _detected;
            hudModel.SuspiciousGlance = _suspiciousGlance;
            hudModel.PoliceInside = _dispatch != null && _dispatch.State == DISPATCH_STATE.ON_SITE;
            hudModel.PoliceTime = _dispatch != null ? _dispatch.RemainingArrivalTime : -1f;
            hudModel.LatestDispatchSummary = _dispatch != null ? _dispatch.LatestSourceSummary : string.Empty;
            hudModel.Result = _result;
            hudModel.ContextPrompt = _contextPrompt;
            hudModel.ChannelProgress = _channelingDrawer != null && _channelDuration > 0f ? Mathf.Clamp01(_channelElapsed / _channelDuration) : 0f;
            hudModel.PlayerPosition = _playerTrans != null ? _playerTrans.position : Vector3.zero;
            hudModel.SelectedObserverIndex = _selectedDebugObserverIndex;
            hudModel.Topology = _map?.Topology;
            hudModel.LayoutSummary = _map != null ? _map.LayoutSummary : string.Empty;
            hudModel.EntryPosition = _map != null ? _map.EntryPosition : Vector3.zero;
            hudModel.PoliceEntryPosition = _map != null ? _map.PoliceEntryPosition : Vector3.zero;
            hudModel.PoliceCoordinator = _policeCoordinator;
            hudModel.DebugLogs = DEBUG_LOGS;
        }

        private void UpdatePlayer(Keyboard keyboard, float deltaTime)
        {
            if (_activeHidingSpot != null)
            {
                _contextPrompt = "[E] Exit Closet";
                if (keyboard.eKey.wasPressedThisFrame)
                {
                    ExitCloset();
                }
                return;
            }

            Vector3 direction = new(
                (keyboard.dKey.isPressed ? 1f : 0f) - (keyboard.aKey.isPressed ? 1f : 0f),
                0f,
                (keyboard.wKey.isPressed ? 1f : 0f) - (keyboard.sKey.isPressed ? 1f : 0f));
            bool sprint = keyboard.leftShiftKey.isPressed || keyboard.rightShiftKey.isPressed;

            if (direction.sqrMagnitude > 0.01f && _channelingDrawer != null)
            {
                _channelingDrawer = null;
                _channelElapsed = 0f;
            }

            Vector3 before = _playerTrans.position;
            _controller.Move((direction.normalized * (sprint ? 5.25f : 3.1f) + Vector3.down * 4f) * deltaTime);
            if (direction.sqrMagnitude > 0f)
            {
                _playerTrans.rotation = Quaternion.LookRotation(direction);
                if (sprint && Time.time >= _nextFootstep && (_playerTrans.position - before).sqrMagnitude > 0.00002f)
                {
                    NoiseProvider.Emit(new NoiseData(_playerTrans.position, 5.6f, 0.82f, NOISE_TYPE.RUN, Time.time, _playerTrans.gameObject));
                    _nextFootstep = Time.time + 0.45f;
                }
            }

            if (_channelingDrawer != null)
            {
                if (!InReach(_channelingDrawer.ObservePosition, 1.55f))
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

            RefreshContextPromptAndInteract(keyboard.eKey.wasPressedThisFrame);

            if (_decoyReady && keyboard.qKey.wasPressedThisFrame)
            {
                Vector3 origin = _playerTrans.position + Vector3.up * 0.7f;
                Vector3 forward = _playerTrans.forward;
                float distance = Physics.Raycast(origin, forward, out RaycastHit hit, 4f, HeistMap.OBSTACLES, QueryTriggerInteraction.Ignore)
                    ? Mathf.Max(0f, hit.distance - 0.45f)
                    : 4f;
                if (distance >= 0.6f)
                {
                    Vector3 noisePosition = _playerTrans.position + forward * distance;
                    NoiseProvider.Emit(new NoiseData(noisePosition, 8.7f, 1f, NOISE_TYPE.DECOY, Time.time, _playerTrans.gameObject));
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

            // Find closest interactable (EvidenceObject or Closet HidingSpot).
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
                    if (!bestEvidence.CurrentOpen)
                    {
                        _contextPrompt = "[E] Open Drawer";
                        if (interactPressed)
                        {
                            _channelingDrawer = bestEvidence;
                            _channelTargetOpenState = true;
                            _channelDuration = DRAWER_OPEN_DURATION;
                            _channelElapsed = 0f;
                        }
                    }
                    else
                    {
                        _contextPrompt = "[E] Close Drawer (0.5s)";
                        if (interactPressed)
                        {
                            _channelingDrawer = bestEvidence;
                            _channelTargetOpenState = false;
                            _channelDuration = DRAWER_CLOSE_DURATION;
                            _channelElapsed = 0f;
                        }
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
            _hidingExitPosition = _playerTrans.position;
            _activeHidingSpot = spot;
            _controller.enabled = false;
            _playerTrans.position = spot.transform.position + Vector3.up * 0.1f;
            if (_playerVisualRoot != null)
            {
                _playerVisualRoot.SetActive(false);
            }
        }

        private void ExitCloset()
        {
            _activeHidingSpot = null;
            _playerTrans.position = _hidingExitPosition;
            _controller.enabled = true;
            if (_playerVisualRoot != null)
            {
                _playerVisualRoot.SetActive(true);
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
            if (ignoreShelfOccluder)
            {
                // Ensure no wall blocks the midpoint up to 65% of the distance so we cannot loot through a wall while allowing furniture front contact.
                float checkDist = Mathf.Max(0f, offset.magnitude - 0.55f);
                return checkDist <= 0.05f || !Physics.Raycast(_playerTrans.position + Vector3.up * 0.7f, offset.normalized, checkDist, HeistMap.OBSTACLES, QueryTriggerInteraction.Ignore);
            }
            return offset.magnitude <= 0.01f || !Physics.Raycast(_playerTrans.position + Vector3.up * 0.7f, offset.normalized, offset.magnitude, HeistMap.OBSTACLES, QueryTriggerInteraction.Ignore);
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
            foreach (HeistObserver observer in OBSERVERS)
            {
                if (observer.TryGetComponent(out NavMeshAgent agent) && agent.isOnNavMesh)
                {
                    agent.isStopped = true;
                }
            }
        }

        private void OnGUI()
        {
            _hud?.Draw(_camera, OBSERVERS);
        }

        private void OnDestroy()
        {
            foreach (Material material in MATERIALS.Values)
            {
                Destroy(material);
            }
        }
    }
}
