using System.Collections.Generic;
using HideSeek.AI;
using Unity.AI.Navigation;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.InputSystem;

namespace RunAway.Prototype
{
    public sealed class SearchPreview : MonoBehaviour, IPlayerVisibilityState
    {
        [SerializeField] private ChaseAIConfig _guardConfig;

        private static readonly Vector3 PLAYER_START = new(8.8f, 0f, 8f);
        private static readonly Vector3 GUARD_START = new(4f, 0f, 8f);
        private static readonly Vector3[] DEMO_ROUTE = { new(15f, 0f, 8f), new(15f, 0f, 13.2f), new(21.5f, 0f, 13.2f), new(21.5f, 0f, 14.9f) };
        private static readonly Vector3[] GUARD_ROUTE = { GUARD_START, new(9f, 0f, 8f), new(9f, 0f, 12.8f), new(15f, 0f, 8f), new(15f, 0f, 2.7f), new(21f, 0f, 8f) };
        private static readonly Color GUARD_COLOR = new(1f, 0.44f, 0.32f);
        private static readonly Color WALL_COLOR = new(0.34f, 0.42f, 0.50f);

        private readonly Dictionary<Color, Material> MATERIALS = new();
        private readonly SearchPreview_presenter PRESENTER = new();
        private Camera _camera;
        private NavMeshSurface _surface;
        private HeistSearchMap _searchMap;
        private GameObject _actorsObj;
        private CharacterController _player;
        private HeistObserver _guard;
        private ChaseAIPerception _perception;
        private NavMeshAgent _agent;
        private GameObject _lastSeenObj;
        private int _waypoint;
        private float _demoStartTime;
        private float _resumeTimeScale;
        private bool _demoEnabled;
        private bool _routeStarted;
        private bool _paused;
        private bool _captured;
        private bool _showWeights = true;

        public bool IsFullyHidden => false;

        private void Start()
        {
            _camera = new GameObject("Top-down Camera").AddComponent<Camera>();
            _camera.transform.SetParent(transform, false);
            _camera.transform.SetPositionAndRotation(new Vector3(12f, 24f, 8f), Quaternion.Euler(90f, 0f, 0f));
            _camera.clearFlags = CameraClearFlags.SolidColor;
            _camera.backgroundColor = new Color(0.035f, 0.052f, 0.072f);
            _camera.orthographic = true;
            _camera.orthographicSize = 10.5f;

            if (_guardConfig == null)
            {
                PRESENTER.Model.Message = "Guard configuration is missing.";
                return;
            }

            BuildFloorPlan();
            _searchMap = new HeistSearchMap();
            if (_searchMap.Points.Count == 0 || !NavMesh.SamplePosition(GUARD_START, out _, 0.6f, NavMesh.AllAreas))
            {
                PRESENTER.Model.Message = "The preview could not create a walkable NavMesh.";
                return;
            }
            ResetPreview(true);
        }

        private void BuildFloorPlan()
        {
            Transform geometryTrans = new GameObject("Eight-room floor plan").transform;
            geometryTrans.SetParent(transform, false);
            CreateBlock("Floor", geometryTrans, new Vector3(12f, -0.2f, 8f), new Vector3(24f, 0.4f, 16f), new Color(0.11f, 0.15f, 0.20f), true);
            Wall(geometryTrans, 12f, 0f, 24f, 0.24f);
            Wall(geometryTrans, 12f, 16f, 24f, 0.24f);
            Wall(geometryTrans, 0f, 8f, 0.24f, 16f);
            Wall(geometryTrans, 24f, 8f, 0.24f, 16f);

            Color northRoom = new(0.15f, 0.21f, 0.28f);
            Color southRoom = new(0.17f, 0.22f, 0.27f);
            for (int column = 0; column < 4; column++)
            {
                float x = column * 6f;
                CreateBlock("North room floor", geometryTrans, new Vector3(x + 3f, 0.009f, 13f), new Vector3(5.76f, 0.016f, 5.76f), northRoom);
                CreateBlock("South room floor", geometryTrans, new Vector3(x + 3f, 0.009f, 3f), new Vector3(5.76f, 0.016f, 5.76f), southRoom);
                for (int row = 0; row < 2; row++)
                {
                    float z = 6f + row * 4f;
                    Wall(geometryTrans, x + 0.78f, z, 1.56f, 0.24f);
                    Wall(geometryTrans, x + 5.22f, z, 1.56f, 0.24f);
                }
            }

            // A central corridor and openings between neighboring rooms create alternate routes.
            for (int column = 1; column < 4; column++)
            {
                float x = column * 6f;
                Wall(geometryTrans, x, 0.80f, 0.24f, 1.60f);
                Wall(geometryTrans, x, 4.95f, 0.24f, 2.10f);
                Wall(geometryTrans, x, 11.05f, 0.24f, 2.10f);
                Wall(geometryTrans, x, 15.20f, 0.24f, 1.60f);
            }

            _surface = geometryTrans.gameObject.AddComponent<NavMeshSurface>();
            _surface.collectObjects = CollectObjects.Children;
            _surface.layerMask = HeistMap.OBSTACLES;
            _surface.useGeometry = NavMeshCollectGeometry.PhysicsColliders;
            Physics.SyncTransforms();
            _surface.BuildNavMesh();
        }

        private void ResetPreview(bool demoEnabled)
        {
            SetPaused(false);
            if (_actorsObj != null)
            {
                _actorsObj.SetActive(false);
                Destroy(_actorsObj);
            }
            _actorsObj = new GameObject("Preview actors");
            _actorsObj.transform.SetParent(transform, false);
            _captured = false;
            _demoEnabled = demoEnabled;
            _routeStarted = false;
            _waypoint = 0;
            _demoStartTime = Time.time;

            GameObject playerObj = new("Player");
            playerObj.layer = 2;
            Transform playerTrans = playerObj.transform;
            playerTrans.SetParent(_actorsObj.transform, false);
            playerTrans.SetPositionAndRotation(PLAYER_START, Quaternion.LookRotation(Vector3.right));
            _player = playerObj.AddComponent<CharacterController>();
            _player.height = 1.45f;
            _player.radius = 0.34f;
            _player.center = Vector3.up * 0.725f;
            _player.stepOffset = 0.15f;
            _player.minMoveDistance = 0f;
            Transform targetTrans = new GameObject("Sight target").transform;
            targetTrans.SetParent(playerTrans, false);
            targetTrans.localPosition = Vector3.up * 0.78f;
            _lastSeenObj = CreateBlock("Last seen", _actorsObj.transform, Vector3.zero, new Vector3(0.6f, 0.06f, 0.6f), new Color(0.54f, 0.82f, 0.78f));
            _lastSeenObj.transform.localRotation = Quaternion.Euler(0f, 45f, 0f);
            _lastSeenObj.SetActive(false);

            GameObject guardObj = new("Guard");
            guardObj.SetActive(false);
            guardObj.transform.SetParent(_actorsObj.transform, false);
            guardObj.transform.SetPositionAndRotation(GUARD_START, Quaternion.LookRotation(Vector3.right));
            if (NavMesh.SamplePosition(GUARD_START, out NavMeshHit hit, 0.6f, NavMesh.AllAreas))
            {
                guardObj.transform.position = hit.position;
            }
            DrawActor(guardObj.transform, GUARD_COLOR);
            _guard = guardObj.AddComponent<HeistObserver>();
            _guard.Setup(HEIST_ROLE.GUARD, _guardConfig, targetTrans, _searchMap, GUARD_ROUTE, _lastSeenObj, null, OnCapturedActioned, useObservedMotion: true);
            _agent = guardObj.GetComponent<NavMeshAgent>();
            _perception = guardObj.GetComponent<ChaseAIPerception>();
            guardObj.SetActive(true);
            Physics.SyncTransforms();
            PRESENTER.Model.UpdateSight(_perception.EyeTrans.position, _guard.transform.forward, _guardConfig.SightRange, _guardConfig.HorizontalSightAngle);
        }

        private void Update()
        {
            _camera.orthographicSize = Mathf.Max(10.7f, 13.7f / _camera.aspect);
            if (_guard == null)
            {
                return;
            }

            Keyboard keyboard = Keyboard.current;
            if (keyboard != null)
            {
                if (keyboard.rKey.wasPressedThisFrame)
                {
                    ResetPreview(false);
                }
                if (keyboard.tKey.wasPressedThisFrame)
                {
                    ResetPreview(true);
                }
                if (keyboard.spaceKey.wasPressedThisFrame)
                {
                    SetPaused(!_paused);
                }
                if (keyboard.f3Key.wasPressedThisFrame)
                {
                    _showWeights = !_showWeights;
                }
            }

            if (!_paused && !_captured)
            {
                UpdatePlayer(keyboard);
                _guard.Tick(Time.deltaTime);
            }

            SearchPreview_model model = PRESENTER.Model;
            model.Camera = _camera;
            model.Search = _guard.ActiveSearch;
            model.PlayerPosition = _player.transform.position;
            model.PlayerDirection = _player.transform.forward;
            model.GuardStatus = _guard.DisplayStatus;
            model.Detection = _guard.Observation.DetectionRatio;
            model.ShowWeights = _showWeights;
            model.Automatic = _demoEnabled;
            model.Paused = _paused;
            model.Captured = _captured;
            model.LastSeen = _lastSeenObj.activeSelf ? _lastSeenObj.transform.position : null;
            model.Destination = model.Search != null && _agent.isOnNavMesh && (_agent.hasPath || _agent.pathPending) ? _agent.destination : null;
            model.UpdateGhosts();
            if (!_paused)
            {
                model.UpdateSight(_perception.EyeTrans.position, _guard.transform.forward, _guardConfig.SightRange, _guardConfig.HorizontalSightAngle);
            }
        }

        private void UpdatePlayer(Keyboard keyboard)
        {
            Vector3 direction = Vector3.zero;
            bool sprint = false;
            if (keyboard != null)
            {
                direction = new Vector3((keyboard.dKey.isPressed ? 1f : 0f) - (keyboard.aKey.isPressed ? 1f : 0f), 0f, (keyboard.wKey.isPressed ? 1f : 0f) - (keyboard.sKey.isPressed ? 1f : 0f));
                sprint = keyboard.leftShiftKey.isPressed || keyboard.rightShiftKey.isPressed;
            }

            float speed = sprint ? 5.4f : 3.25f;
            if (direction.sqrMagnitude > 0f)
            {
                _demoEnabled = false;
            }
            else if (_demoEnabled && _waypoint < DEMO_ROUTE.Length)
            {
                _routeStarted |= _guard.Status == nameof(HEIST_BEHAVIOR.CHASE) || Time.time >= _demoStartTime + 1.55f;
                if (_routeStarted)
                {
                    direction = DEMO_ROUTE[_waypoint] - _player.transform.position;
                    direction.y = 0f;
                    speed = Mathf.Min(5.4f, direction.magnitude / Mathf.Max(Time.deltaTime, 0.0001f));
                    if (direction.sqrMagnitude < 0.035f)
                    {
                        _waypoint++;
                    }
                }
            }
            _player.Move((direction.normalized * speed + Vector3.down * 3f) * Time.deltaTime);
            if (direction.sqrMagnitude > 0.001f)
            {
                _player.transform.rotation = Quaternion.LookRotation(direction);
            }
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
            _captured = true;
            if (_agent.isOnNavMesh)
            {
                _agent.isStopped = true;
            }
        }

        private void OnGUI()
        {
            PRESENTER.Draw();
        }

        private void OnDisable()
        {
            SetPaused(false);
        }

        private void OnDestroy()
        {
            if (_surface != null)
            {
                _surface.RemoveData();
                Destroy(_surface.navMeshData);
            }
            foreach (Material material in MATERIALS.Values)
            {
                Destroy(material);
            }
        }

        private void Wall(Transform parentTrans, float x, float z, float width, float depth)
        {
            GameObject wallObj = CreateBlock("Wall", parentTrans, new Vector3(x, 0.65f, z), new Vector3(width, 1.30f, depth), WALL_COLOR, true);
            NavMeshModifier modifier = wallObj.AddComponent<NavMeshModifier>();
            modifier.overrideArea = true;
            modifier.area = 1;
        }

        private void DrawActor(Transform parentTrans, Color color)
        {
            CreateBlock("Body", parentTrans, Vector3.up * 0.56f, new Vector3(0.68f, 0.20f, 0.70f), color);
            CreateBlock("Facing", parentTrans, new Vector3(0f, 0.58f, 0.43f), new Vector3(0.21f, 0.17f, 0.24f), color);
        }

        private GameObject CreateBlock(string blockName, Transform parentTrans, Vector3 position, Vector3 size, Color color, bool solid = false)
        {
            GameObject blockObj = GameObject.CreatePrimitive(PrimitiveType.Cube);
            blockObj.name = blockName;
            blockObj.transform.SetParent(parentTrans, false);
            blockObj.transform.localPosition = position;
            blockObj.transform.localScale = size;
            if (!solid)
            {
                blockObj.layer = 2;
                blockObj.GetComponent<Collider>().enabled = false;
            }
            if (!MATERIALS.TryGetValue(color, out Material material))
            {
                Shader shader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
                material = new Material(shader) { color = color };
                MATERIALS.Add(color, material);
            }
            blockObj.GetComponent<Renderer>().sharedMaterial = material;
            return blockObj;
        }
    }
}
