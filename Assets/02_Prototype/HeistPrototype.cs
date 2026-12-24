using System.Collections.Generic;
using RunAway.AI;
using RunAway.Showcase;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.InputSystem;

namespace RunAway.Prototype
{
    public sealed class HeistPrototype : MonoBehaviour, IPlayerVisibilityState
    {
        private const float DRAWER_OPEN_DURATION = 0.28f;
        private const float DRAWER_CLOSE_DURATION = 0.52f;
        private const float NPC_STEP_SPACING = 0.95f;
        private const float NPC_STEP_RANGE = 14f;

        private sealed class ActorMotion
        {
            private readonly Transform UPPER_LEFT;
            private readonly Transform UPPER_RIGHT;
            private readonly Transform LEG_LEFT;
            private readonly Transform LEG_RIGHT;
            private float _phase;
            private float _strength;

            public ActorMotion(Transform modelTrans)
            {
                UPPER_LEFT = modelTrans.Find("UpperArm_L");
                UPPER_RIGHT = modelTrans.Find("UpperArm_R");
                LEG_LEFT = modelTrans.Find("Thigh_L");
                LEG_RIGHT = modelTrans.Find("Thigh_R");
                modelTrans.Find("Forearm_L").SetParent(UPPER_LEFT, true);
                modelTrans.Find("Forearm_R").SetParent(UPPER_RIGHT, true);
                modelTrans.Find("Hand_L").SetParent(UPPER_LEFT.Find("Forearm_L"), true);
                modelTrans.Find("Hand_R").SetParent(UPPER_RIGHT.Find("Forearm_R"), true);
                modelTrans.Find("Shin_L").SetParent(LEG_LEFT, true);
                modelTrans.Find("Shin_R").SetParent(LEG_RIGHT, true);
                modelTrans.Find("Foot_L").SetParent(LEG_LEFT.Find("Shin_L"), true);
                modelTrans.Find("Foot_R").SetParent(LEG_RIGHT.Find("Shin_R"), true);
                Tick(0f, 0f);
            }

            public void Tick(float distance, float deltaTime)
            {
                _phase = Mathf.Repeat(_phase + distance * 7f, Mathf.PI * 2f);
                _strength = Mathf.MoveTowards(_strength, distance > 0.001f ? 1f : 0f, deltaTime * 8f);
                float swing = Mathf.Sin(_phase) * _strength;
                UPPER_LEFT.localRotation = Quaternion.Euler(-swing * 21f, 0f, -51f);
                UPPER_RIGHT.localRotation = Quaternion.Euler(swing * 21f, 0f, 51f);
                LEG_LEFT.localRotation = Quaternion.Euler(swing * 24f, 0f, 0f);
                LEG_RIGHT.localRotation = Quaternion.Euler(-swing * 24f, 0f, 0f);
            }
        }

        private sealed class ActorPresentation
        {
            public readonly GameObject VISUAL_OBJ;
            public readonly AudioSource STEP_SOURCE;
            public readonly AudioLowPassFilter STEP_FILTER;
            public readonly ActorMotion MOTION;
            public Vector3 PreviousPosition;
            public float StepDistance;

            public ActorPresentation(GameObject visualObj, ActorMotion motion, bool hasFootsteps)
            {
                VISUAL_OBJ = visualObj;
                MOTION = motion;
                Transform actorTrans = visualObj.transform.parent;
                PreviousPosition = actorTrans.position;
                if (hasFootsteps)
                {
                    STEP_SOURCE = actorTrans.gameObject.AddComponent<AudioSource>();
                    STEP_SOURCE.playOnAwake = false;
                    STEP_SOURCE.spatialBlend = 1f;
                    STEP_SOURCE.dopplerLevel = 0f;
                    STEP_SOURCE.rolloffMode = AudioRolloffMode.Linear;
                    STEP_SOURCE.minDistance = 3f;
                    STEP_SOURCE.maxDistance = NPC_STEP_RANGE;
                    STEP_FILTER = actorTrans.gameObject.AddComponent<AudioLowPassFilter>();
                    STEP_FILTER.lowpassResonanceQ = 1f;
                }
            }
        }

        [SerializeField] private ChaseAIConfig _guardConfig;
        [SerializeField] private int _initialSeed = 412;
        [SerializeField, Min(1f)] private float _policeDelay = 45f;

        private static readonly Color PLAYER_COLOR = new(0.38f, 0.87f, 0.74f);
        private static readonly Color GUARD_COLOR = new(0.99f, 0.40f, 0.29f);
        private static readonly Color CIVILIAN_COLOR = new(0.88f, 0.68f, 0.46f);
        private static readonly Color POLICE_COLOR = new(0.40f, 0.68f, 1f);

        private readonly Dictionary<Color, Material> MATERIALS = new();
        private readonly List<HeistObserver> OBSERVERS = new(6);
        private readonly List<HeistObserver> VISIBLE_OBSERVERS = new(6);
        private readonly Dictionary<Transform, ActorPresentation> ACTOR_PRESENTATIONS = new(6);
        private readonly List<CivilianAI> CIVILIANS = new(2);
        private readonly HeistDebugLogBuffer DEBUG_LOGS = new();
        private readonly PlayerFootsteps FOOTSTEPS = new();
        private readonly HeistArt ART = new();
        private readonly HeistRun_view RUN_VIEW = new();

        private HeistMap _map;
        private HeistSearchMap _searchMap;
        private PoliceDispatchSystem _dispatch;
        private PoliceTeamCoordinator _policeCoordinator;
        private Camera _camera;
        private CharacterController _controller;
        private Transform _targetTrans;
        private Transform _playerTrans;
        private Transform _listenerTrans;
        private AudioClip _npcFootstepClip;
        private GameObject _playerVisualRoot;
        private ActorMotion _playerMotion;
        private HeistHud_presenter _hud;
        private HeistRunProgress _run;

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
        private string _result;
        private string _contextPrompt = string.Empty;
        private bool _detected;
        private bool _suspiciousGlance;
        private bool _decoyReady;
        private bool _debug;
        private bool _serviceExitFound;
        private bool _practice;
        private int _queuedHome = -1;
        private string _startError = string.Empty;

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
            Light keyLight = new GameObject("House key light").AddComponent<Light>();
            keyLight.transform.SetParent(transform, false);
            keyLight.transform.rotation = Quaternion.Euler(47f, -35f, 0f);
            keyLight.type = LightType.Directional;
            keyLight.color = new Color(1f, 0.93f, 0.82f);
            keyLight.intensity = 1.36f;
            keyLight.shadows = LightShadows.Soft;
            _npcFootstepClip = Resources.Load<AudioClip>("HeistNpcFootstep");
            _listenerTrans = new GameObject("Player Audio Listener").AddComponent<AudioListener>().transform;
            _listenerTrans.SetParent(transform, false);
            _listenerTrans.rotation = Quaternion.identity;
            _hud = new HeistHud_presenter();
            _run = new HeistRunProgress(_initialSeed);
        }

        private void CloseOperation()
        {
            if (_map != null)
            {
                _map.Dispose();
            }
            _map = null;
            _playerTrans = null;
            _targetTrans = null;
            _playerVisualRoot = null;
            _playerMotion = null;
            _dispatch = null;
            _policeCoordinator = null;
            OBSERVERS.Clear();
            VISIBLE_OBSERVERS.Clear();
            ACTOR_PRESENTATIONS.Clear();
            CIVILIANS.Clear();
        }

        private void StartOperation(int homeIndex, bool practice = false)
        {
            if (_guardConfig == null)
            {
                _startError = "The AI configuration is missing from the scene.";
                return;
            }
            int seed = _initialSeed;
            if (!practice && !_run.Begin(homeIndex, out seed))
            {
                return;
            }

            HeistIncidentIds.Reset();
            DEBUG_LOGS.Clear();
            _nextActorId = 1;
            _selectedDebugObserverIndex = 0;
            _seed = seed;
            _practice = practice;
            _value = 0;
            _totalAvailableValue = 0;
            _result = string.Empty;
            _contextPrompt = string.Empty;
            FOOTSTEPS.Reset();
            _hud.Model.FootstepPulses.Clear();
            _detected = false;
            _suspiciousGlance = false;
            _decoyReady = true;
            _serviceExitFound = false;
            _activeHidingSpot = null;
            _channelingDrawer = null;
            _channelElapsed = 0f;

            _map = new HeistMap(transform, seed, MATERIALS, homeIndex, ART);
            _searchMap = new HeistSearchMap(_map.Topology, HeistMap.OBSTACLES);
            if (_searchMap.Points.Count == 0)
            {
                if (!practice)
                {
                    _run.CancelStart();
                }
                CloseOperation();
                _startError = "This location has no walkable NavMesh.";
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
            _playerVisualRoot = DrawActor(_playerTrans, PLAYER_COLOR, "Player", out _playerMotion);

            SpawnCivilian(_map.CivilianStart);
            if (homeIndex == 1)
            {
                SpawnGuard(_map.GuardStart, _map.PatrolPoints);
            }
            Physics.SyncTransforms();
            UpdateCamera();
        }

        private void SpawnCivilian(Vector3 position)
        {
            if (_map.Facilities.Count == 0)
            {
                return;
            }
            position = SampleSpawnPosition(position);
            int id = _nextActorId++;
            GameObject actorObj = CreateActorShell($"CIVILIAN#{id}", position, 0f, CIVILIAN_COLOR, "Civilian");
            HeistObserver observer = actorObj.AddComponent<HeistObserver>();
            observer.SetupRoleBrain(HEIST_ROLE.CIVILIAN, _guardConfig, _targetTrans, HeistMap.OBSTACLES, (movement, perception, agent) =>
            {
                CivilianAI civ = new(
                    id,
                    actorObj,
                    _guardConfig,
                    movement,
                    perception,
                    agent,
                    _map.AIEnvironment,
                    _dispatch,
                    DEBUG_LOGS,
                    _seed, _map.InitialCivilianFacilityIndex, _map.SeededCivilianPersonality, _map.SeededInitialRoutineHoldSeconds);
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
            GameObject actorObj = CreateActorShell($"GUARD#{id}", position, 0f, GUARD_COLOR, "Guard");
            GameObject markerObj = CreateLastSeenMarker();
            HeistObserver observer = actorObj.AddComponent<HeistObserver>();
            observer.SetupRoleBrain(HEIST_ROLE.GUARD, _guardConfig, _targetTrans, HeistMap.OBSTACLES, (movement, perception, agent) =>
            {
                return new GuardAI(
                    id,
                    _guardConfig,
                    movement,
                    perception,
                    agent,
                    _map.AIEnvironment,
                    _searchMap,
                    patrol,
                    _dispatch,
                    CIVILIANS,
                    markerObj,
                    OnCapturedActioned,
                    DEBUG_LOGS, confirmManagedLoss: true);
            });
            actorObj.SetActive(true);
            OBSERVERS.Add(observer);
        }

        private void SpawnPoliceOfficer(Vector3 position, float yaw)
        {
            position = SampleSpawnPosition(position);
            int id = _nextActorId++;
            GameObject actorObj = CreateActorShell($"POLICE#{id}", position, yaw, POLICE_COLOR, "Police");
            GameObject markerObj = CreateLastSeenMarker();
            HeistObserver observer = actorObj.AddComponent<HeistObserver>();
            observer.SetupRoleBrain(HEIST_ROLE.POLICE, _guardConfig, _targetTrans, HeistMap.OBSTACLES, (movement, perception, agent) =>
                new PoliceAI(
                    id,
                    _guardConfig,
                    movement,
                    perception,
                    agent,
                    _map.AIEnvironment,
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

        private GameObject CreateActorShell(string actorName, Vector3 position, float yaw, Color color, string modelName)
        {
            GameObject actorObj = new(actorName);
            actorObj.SetActive(false);
            Transform actorTrans = actorObj.transform;
            actorTrans.SetParent(_map.Root, false);
            actorTrans.SetPositionAndRotation(position, Quaternion.Euler(0f, yaw, 0f));
            GameObject visualObj = DrawActor(actorTrans, color, modelName, out ActorMotion motion);
            visualObj.SetActive(false);
            ACTOR_PRESENTATIONS.Add(actorTrans, new ActorPresentation(visualObj, motion, _npcFootstepClip != null));
            return actorObj;
        }

        private GameObject CreateLastSeenMarker()
        {
            GameObject markerObj = _map.Cube("Last seen", Vector3.zero, new Vector3(0.62f, 0.06f, 0.62f), new Color(0.29f, 0.56f, 0.53f), _map.Root);
            markerObj.transform.rotation = Quaternion.Euler(0f, 45f, 0f);
            markerObj.SetActive(false);
            return markerObj;
        }

        private GameObject DrawActor(Transform actorTrans, Color color, string modelName, out ActorMotion motion)
        {
            GameObject root = new($"{modelName} Visual");
            root.transform.SetParent(actorTrans, false);
            Transform modelTrans = ART.Place(modelName, root.transform, actorTrans.position, actorTrans.rotation, new Vector3(1.30f, 1.57f, 0.45f));
            motion = modelTrans == null ? null : new ActorMotion(modelTrans);
            if (modelTrans != null)
            {
                return root;
            }
            _map.Cube(modelName, new Vector3(0f, 0.56f, 0f), new Vector3(0.66f, 0.17f, 0.68f), color, root.transform);
            _map.Cube("Facing", new Vector3(0f, 0.58f, 0.46f), new Vector3(0.20f, 0.16f, 0.29f), color, root.transform);
            return root;
        }

        private void Update()
        {
            Keyboard keyboard = Keyboard.current;
            if (_map == null)
            {
                UpdateBriefing(keyboard);
                return;
            }
            if (!string.IsNullOrEmpty(_result) && keyboard != null && keyboard.enterKey.wasPressedThisFrame)
            {
                CloseOperation();
                return;
            }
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
                if (_debug && string.IsNullOrEmpty(_result) && keyboard.pKey.wasPressedThisFrame && _dispatch.State == DISPATCH_STATE.DISPATCHED)
                {
                    _dispatch.MarkPoliceArrived();
                    SpawnPoliceOfficer(_map.PoliceEntryPosition, _map.PoliceEntryYaw);
                    DEBUG_LOGS.Record("SYSTEM", "DISPATCHED", "ON_SITE", 0, "Debug fast-spawned Police");
                }
                if (string.IsNullOrEmpty(_result))
                {
                    if (keyboard.escapeKey.wasPressedThisFrame)
                    {
                        Finish("WITHDREW");
                    }
                    else
                    {
                        UpdatePlayer(keyboard, Time.deltaTime);
                    }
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
            hudModel.Cash = _run.Cash;
            hudModel.AttemptsLeft = _run.Paid ? 0 : _run.Remaining;
            hudModel.Practice = _practice;
            hudModel.PaymentMade = !_practice && _run.Paid;
            hudModel.RunEnded = !_practice && _run.Ended;
            hudModel.DecoyReady = _decoyReady;
            hudModel.Debug = _debug;
            hudModel.Hidden = IsFullyHidden;
            hudModel.Detected = _detected;
            hudModel.SuspiciousGlance = _suspiciousGlance;
            hudModel.PoliceInside = _dispatch != null && _dispatch.State == DISPATCH_STATE.ON_SITE;
            hudModel.PoliceTime = _dispatch != null ? _dispatch.RemainingArrivalTime : -1f;
            hudModel.LatestDispatchSummary = _dispatch != null ? _dispatch.LatestSourceSummary : string.Empty;
            hudModel.InitialDispatchSummary = _dispatch != null ? _dispatch.InitialSourceSummary : string.Empty;
            hudModel.Result = _result;
            hudModel.ContextPrompt = _contextPrompt;
            hudModel.ChannelProgress = _channelingDrawer != null && _channelDuration > 0f ? Mathf.Clamp01(_channelElapsed / _channelDuration) : 0f;
            hudModel.PlayerPosition = _playerTrans != null ? _playerTrans.position : Vector3.zero;
            hudModel.SelectedObserverIndex = _selectedDebugObserverIndex;
            hudModel.Topology = _map?.Topology;
            hudModel.LayoutSummary = _map != null ? _map.LayoutSummary : string.Empty;
            hudModel.EntryPosition = _map != null ? _map.EntryPosition : Vector3.zero;
            hudModel.ServiceExitFound = _serviceExitFound;
            hudModel.ServiceExitPosition = _map.ServiceExitPosition;
            hudModel.PoliceEntryPosition = _map != null ? _map.PoliceEntryPosition : Vector3.zero;
            hudModel.PoliceCoordinator = _policeCoordinator;
            hudModel.DebugLogs = DEBUG_LOGS;
        }

        private void UpdateBriefing(Keyboard keyboard)
        {
            int choice = _queuedHome;
            _queuedHome = -1;
            if (keyboard != null)
            {
                if (_run.Ended && keyboard.enterKey.wasPressedThisFrame)
                {
                    choice = 2;
                }
                else if (!_run.Ended && keyboard.digit1Key.wasPressedThisFrame)
                {
                    choice = 0;
                }
                else if (!_run.Ended && keyboard.digit2Key.wasPressedThisFrame)
                {
                    choice = 1;
                }
                else if (!_run.Ended && keyboard.pKey.wasPressedThisFrame)
                {
                    choice = 3;
                }
            }
            if (choice == 2 && _run.Ended)
            {
                _run.NewRun();
            }
            else if (choice >= 0 && choice < 2)
            {
                _startError = string.Empty;
                StartOperation(choice);
            }
            else if (choice == 3 && !_run.Ended)
            {
                _startError = string.Empty;
                StartOperation(0, practice: true);
            }
        }

        private void UpdateCamera()
        {
            Quaternion look = Quaternion.Euler(83f, 0f, 0f);
            _camera.transform.SetPositionAndRotation(_playerTrans.position - look * Vector3.forward * 22f, look);
            _camera.orthographicSize = Mathf.Max(5f, 6.75f / _camera.aspect);
        }

        private void LateUpdate()
        {
            VISIBLE_OBSERVERS.Clear();
            var footstepPulses = _hud.Model.FootstepPulses;
            while (footstepPulses.Count > 0 && footstepPulses.Peek().ExpiresAt <= Time.time)
            {
                footstepPulses.Dequeue();
            }
            if (_targetTrans == null)
            {
                return;
            }

            Vector3 playerEye = _targetTrans.position;
            _listenerTrans.position = playerEye;
            UpdateCamera();
            if (!IsFullyHidden && !_serviceExitFound && PlanarDistanceSq(playerEye, _map.ServiceExitPosition) <= 31.36f && !_map.IsPlayerSightBlocked(playerEye, _map.ServiceExitPosition + Vector3.up * 0.72f))
            {
                _serviceExitFound = true;
                _map.ServiceDoorTrans?.gameObject.SetActive(true);
            }
            foreach (EvidenceObject evidence in _map.EvidenceObjects)
            {
                bool canSee = !IsFullyHidden && PlanarDistanceSq(playerEye, evidence.ObservePosition) <= 64f && !_map.IsPlayerSightBlocked(playerEye, evidence.ObservePosition);
                evidence.SetLootVisibility(canSee);
            }
            bool operationInProgress = string.IsNullOrEmpty(_result);
            foreach (HeistObserver observer in OBSERVERS)
            {
                ActorPresentation actor = ACTOR_PRESENTATIONS[observer.transform];
                bool occluded = IsFullyHidden || _map.IsPlayerSightBlocked(playerEye, observer.EyeTrans.position);
                bool showActor = _debug || !occluded;
                if (actor.VISUAL_OBJ.activeSelf != showActor)
                {
                    actor.VISUAL_OBJ.SetActive(showActor);
                }
                if (!occluded)
                {
                    VISIBLE_OBSERVERS.Add(observer);
                }
                if (operationInProgress && observer.Agent != null)
                {
                    UpdateActorFootsteps(actor, observer.transform.position, playerEye, occluded);
                }
            }
        }

        private void UpdateActorFootsteps(ActorPresentation actor, Vector3 position, Vector3 playerEye, bool occluded)
        {
            if (actor.STEP_SOURCE != null)
            {
                actor.STEP_SOURCE.volume = occluded ? 0.7f : 0.9f;
                actor.STEP_FILTER.cutoffFrequency = occluded ? 2200f : 22000f;
            }
            float travel = Mathf.Sqrt(PlanarDistanceSq(actor.PreviousPosition, position));
            actor.MOTION?.Tick(travel, Time.deltaTime);
            actor.StepDistance += travel;
            actor.PreviousPosition = position;
            if (actor.StepDistance < NPC_STEP_SPACING)
            {
                return;
            }
            actor.StepDistance %= NPC_STEP_SPACING;
            Vector3 offset = position - playerEye;
            if (offset.sqrMagnitude >= NPC_STEP_RANGE * NPC_STEP_RANGE)
            {
                return;
            }
            if (actor.STEP_SOURCE != null)
            {
                actor.STEP_SOURCE.PlayOneShot(_npcFootstepClip);
            }
            if (occluded)
            {
                _hud.Model.FootstepPulses.Enqueue((position, Time.time + HeistHud_model.FOOTSTEP_PULSE_DURATION));
            }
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
            }
            FOOTSTEPS.Tick(_playerTrans.gameObject, before, sprint);
            _playerMotion?.Tick(Mathf.Sqrt(PlanarDistanceSq(before, _playerTrans.position)), deltaTime);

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

            if (string.IsNullOrEmpty(_result) && _decoyReady && keyboard.qKey.wasPressedThisFrame)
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

            bool atMainExit = InReach(_map.EntryPosition, 1.35f);
            bool atServiceExit = _serviceExitFound && InReach(_map.ServiceExitPosition, 1.22f);
            if (atMainExit || atServiceExit)
            {
                _contextPrompt = _value == 0 ? "[E] Leave empty-handed" : $"[E] Extract (${_value})";
                if (interactPressed)
                {
                    Finish(_value > 0 ? "EXTRACTED" : "WITHDREW");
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
            _decoyReady = false;
            Finish("CAUGHT");
        }

        private void Finish(string result)
        {
            if (!string.IsNullOrEmpty(_result))
            {
                return;
            }
            _result = result;
            if (!_practice)
            {
                _run.Settle(result == "EXTRACTED" ? _value : 0);
            }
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
            if (_run == null)
            {
                return;
            }
            if (_map == null)
            {
                int choice = RUN_VIEW.Draw(_run, _startError);
                if (choice >= 0)
                {
                    _queuedHome = choice;
                }
                return;
            }
            _hud.Draw(_camera, _debug ? OBSERVERS : VISIBLE_OBSERVERS);
        }

        private void OnDestroy()
        {
            CloseOperation();
            ART.Dispose();
            foreach (Material material in MATERIALS.Values)
            {
                Destroy(material);
            }
        }
    }
}
