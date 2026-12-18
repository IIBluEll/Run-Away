using System.Collections.Generic;
using HideSeek.AI;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.InputSystem;

namespace RunAway.Prototype
{
    public sealed class HeistPrototype : MonoBehaviour, IPlayerVisibilityState
    {
        [SerializeField] private ChaseAIConfig _guardConfig;
        [SerializeField] private int _initialSeed = 412;
        [SerializeField, Min(1f)] private float _policeDelay = 45f;
        private static readonly Color PLAYER_COLOR = new(0.38f, 0.87f, 0.74f);
        private static readonly Color GUARD_COLOR = new(0.99f, 0.40f, 0.29f);
        private static readonly Color CIVILIAN_COLOR = new(0.88f, 0.68f, 0.46f);
        private static readonly Color POLICE_COLOR = new(0.40f, 0.68f, 1f);
        private readonly Dictionary<Color, Material> MATERIALS = new();
        private readonly List<HeistObserver> OBSERVERS = new(4);
        private HeistMap _map;
        private HeistSearchMap _searchMap;
        private Camera _camera;
        private CharacterController _controller;
        private Transform _targetTrans;
        private Transform _playerTrans;
        private HeistHud_presenter _hud;
        private int _seed;
        private int _value;
        private float _policeAt;
        private float _nextFootstep;
        private Vector3 _reportPosition;
        private string _result;
        private bool _policeDispatched;
        private bool _detected;
        private bool _decoyReady;
        private bool _debug;

        public bool IsFullyHidden => false;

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
            }

            _seed = seed;
            _value = 0;
            _result = string.Empty;
            _nextFootstep = 0f;
            _policeAt = 0f;
            _policeDispatched = false;
            _detected = false;
            _decoyReady = true;
            if (_guardConfig == null)
            {
                _result = "Guard configuration is missing.";
                return;
            }

            _map = new HeistMap(transform, seed, MATERIALS);
            _searchMap = new HeistSearchMap();
            if (_searchMap.Points.Count == 0)
            {
                _result = "No walkable NavMesh was generated.";
                return;
            }

            GameObject playerObj = new("Player", typeof(CharacterController));
            _playerTrans = playerObj.transform;
            _playerTrans.SetParent(_map.Root, false);
            _playerTrans.position = HeistMap.ENTRY;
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
            DrawActor(_playerTrans, PLAYER_COLOR, "Player silhouette");

            Spawn(HEIST_ROLE.GUARD, _map.GuardStart, _map.PatrolPoints, GUARD_COLOR);
            Spawn(HEIST_ROLE.CIVILIAN, _map.CivilianStart, _map.CivilianPoints, CIVILIAN_COLOR);
            Spawn(HEIST_ROLE.CAMERA, _map.CameraPosition, null, new Color(0.72f, 0.58f, 0.94f), _map.CameraFacesNorth ? 0f : 180f);
            Physics.SyncTransforms();
        }

        private HeistObserver Spawn(HEIST_ROLE role, Vector3 position, Vector3[] patrol, Color color, float yaw = 0f)
        {
            if (role != HEIST_ROLE.CAMERA && NavMesh.SamplePosition(position, out NavMeshHit hit, 0.7f, NavMesh.AllAreas))
            {
                position = hit.position;
            }
            GameObject actorObj = new(role.ToString());
            actorObj.SetActive(false);
            Transform actorTrans = actorObj.transform;
            actorTrans.SetParent(_map.Root, false);
            actorTrans.SetPositionAndRotation(position, Quaternion.Euler(0f, yaw, 0f));
            DrawActor(actorTrans, color, role.ToString());
            GameObject markerObj = null;
            if (role == HEIST_ROLE.GUARD || role == HEIST_ROLE.POLICE)
            {
                markerObj = _map.Cube("Last seen", Vector3.zero, new Vector3(0.62f, 0.06f, 0.62f), new Color(0.29f, 0.46f, 0.45f), _map.Root);
                markerObj.transform.rotation = Quaternion.Euler(0f, 45f, 0f);
                markerObj.SetActive(false);
            }
            HeistObserver observer = actorObj.AddComponent<HeistObserver>();
            observer.Setup(role, _guardConfig, _targetTrans, _searchMap, patrol, markerObj, OnReportedActioned, OnCapturedActioned);
            actorObj.SetActive(true);
            OBSERVERS.Add(observer);
            return observer;
        }

        private void DrawActor(Transform actorTrans, Color color, string label)
        {
            _map.Cube(label, new Vector3(0f, 0.56f, 0f), new Vector3(0.66f, 0.17f, 0.68f), color, actorTrans);
            _map.Cube("Facing", new Vector3(0f, 0.58f, 0.46f), new Vector3(0.20f, 0.16f, 0.29f), color, actorTrans);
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
                if (keyboard.rKey.wasPressedThisFrame)
                {
                    bool sameSeed = keyboard.leftShiftKey.isPressed || keyboard.rightShiftKey.isPressed;
                    StartOperation(sameSeed ? _seed : unchecked(_seed + 1));
                }
                if (string.IsNullOrEmpty(_result))
                {
                    UpdatePlayer(keyboard);
                }
            }

            if (string.IsNullOrEmpty(_result))
            {
                if (_policeAt > 0f && Time.time >= _policeAt && !_policeDispatched)
                {
                    _policeDispatched = true;
                    Vector3[] patrol = { HeistMap.POLICE_ENTRY, new(13f, 0f, 8f), new(5f, 0f, 8f), new(4.5f, 0f, 4f), new(17.5f, 0f, 12.5f) };
                    Spawn(HEIST_ROLE.POLICE, HeistMap.POLICE_ENTRY, patrol, POLICE_COLOR, 270f).InvestigateReport(_reportPosition);
                }
                _detected = false;
                foreach (HeistObserver observer in OBSERVERS)
                {
                    observer.Tick(Time.deltaTime);
                    _detected |= observer.Observation.HasLineOfSight && observer.Observation.State == CHASE_AI_VISUAL_STATE.CONFIRMED;
                    if (!string.IsNullOrEmpty(_result))
                    {
                        break;
                    }
                }
            }

            _hud.Model.Seed = _seed;
            _hud.Model.Value = _value;
            _hud.Model.DecoyReady = _decoyReady;
            _hud.Model.Debug = _debug;
            _hud.Model.Detected = _detected;
            _hud.Model.PoliceInside = _policeDispatched;
            _hud.Model.PoliceTime = _policeAt > 0f ? Mathf.Max(0f, _policeAt - Time.time) : -1f;
            _hud.Model.Result = _result;
        }

        private void UpdatePlayer(Keyboard keyboard)
        {
            Vector3 direction = new((keyboard.dKey.isPressed ? 1f : 0f) - (keyboard.aKey.isPressed ? 1f : 0f), 0f, (keyboard.wKey.isPressed ? 1f : 0f) - (keyboard.sKey.isPressed ? 1f : 0f));
            bool sprint = keyboard.leftShiftKey.isPressed || keyboard.rightShiftKey.isPressed;
            Vector3 before = _playerTrans.position;
            _controller.Move((direction.normalized * (sprint ? 5.25f : 3.1f) + Vector3.down * 4f) * Time.deltaTime);
            if (direction.sqrMagnitude > 0f)
            {
                _playerTrans.rotation = Quaternion.LookRotation(direction);
                if (sprint && Time.time >= _nextFootstep && (_playerTrans.position - before).sqrMagnitude > 0.00002f)
                {
                    NoiseProvider.Emit(new NoiseData(_playerTrans.position, 5.6f, 0.82f, NOISE_TYPE.RUN, Time.time, _playerTrans.gameObject));
                    _nextFootstep = Time.time + 0.45f;
                }
            }

            if (keyboard.eKey.wasPressedThisFrame)
            {
                Interact();
            }
            if (_decoyReady && keyboard.qKey.wasPressedThisFrame)
            {
                Vector3 origin = _playerTrans.position + Vector3.up * 0.7f;
                Vector3 forward = _playerTrans.forward;
                float distance = Physics.Raycast(origin, forward, out RaycastHit hit, 4f, HeistMap.OBSTACLES, QueryTriggerInteraction.Ignore) ? Mathf.Max(0f, hit.distance - 0.45f) : 4f;
                if (distance >= 0.6f)
                {
                    Vector3 noisePosition = _playerTrans.position + forward * distance;
                    NoiseProvider.Emit(new NoiseData(noisePosition, 8.7f, 1f, NOISE_TYPE.DECOY, Time.time, _playerTrans.gameObject));
                    _decoyReady = false;
                }
            }
        }

        private void Interact()
        {
            if (InReach(HeistMap.ENTRY, 1.25f) && _value > 0)
            {
                Finish("EXTRACTED");
                return;
            }
            foreach (HeistMap.Loot loot in _map.Valuables)
            {
                if (loot.ITEM_OBJ.activeSelf && InReach(loot.ITEM_OBJ.transform.position, 1.1f))
                {
                    loot.ITEM_OBJ.SetActive(false);
                    _value += loot.VALUE;
                    return;
                }
            }
        }

        private bool InReach(Vector3 position, float radius)
        {
            Vector3 offset = position - _playerTrans.position;
            offset.y = 0f;
            return offset.sqrMagnitude <= radius * radius && !Physics.Raycast(_playerTrans.position + Vector3.up * 0.7f, offset, offset.magnitude, HeistMap.OBSTACLES, QueryTriggerInteraction.Ignore);
        }

        private void OnReportedActioned(Vector3 position)
        {
            if (_policeAt <= 0f)
            {
                _reportPosition = position;
                _policeAt = Time.time + _policeDelay;
            }
        }

        private void OnCapturedActioned()
        {
            _value = 0;
            _decoyReady = false;
            Finish("CAUGHT");
        }

        private void Finish(string result)
        {
            _result = result;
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
