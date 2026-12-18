using System;
using HideSeek.AI;
using UnityEngine;
using UnityEngine.AI;

namespace RunAway.Prototype
{
    internal enum HEIST_ROLE
    {
        GUARD,
        CIVILIAN,
        CAMERA,
        POLICE
    }

    internal enum HEIST_BEHAVIOR
    {
        PATROL,
        CHASE,
        SEARCH,
        REPORT
    }

    public sealed class HeistObserver : MonoBehaviour
    {
        private const float RECOGNITION_TIME = 3f;
        private const float RECOGNITION_DISTANCE = 4f;
        private const float MOTION_SAMPLE_INTERVAL = 0.10f;
        private const float MOTION_MEMORY_TIME = 0.8f;
        private const float STOP_CONFIRM_TIME = 0.25f;
        private const float STOP_SPEED_SQUARED = 0.04f;
        private ChaseAIConfig _config;
        private ChaseAIMovement _movement;
        private ChaseAIPerception _perception;
        private ChaseAIMemory _memory;
        private HeistSearch _search;
        private GameObject _markerObj;
        private Vector3[] _patrol;
        private Vector3 _reportPosition;
        private HEIST_ROLE _role;
        private HEIST_BEHAVIOR _behavior;
        private Action<Vector3> _report;
        private Action _capture;
        private int _patrolIndex;
        private float _nextDestination;
        private float _nextSpread;
        private float _searchEnds;
        private float _reportAt;
        private float _rest;
        private float _baseYaw;
        private float _nextNoise;
        private bool _canReport = true;
        private Vector3 _lastSeen;
        private float _markerEnds;
        private PreviewSearchBehavior _preview;
        private Vector3 _motionSamplePosition;
        private Vector3 _observedVelocity;
        private float _motionSampleTime;
        private float _motionEstimateTime = float.NegativeInfinity;
        private float _observedStillTime;
        private Vector3 _lastVisiblePosition;
        private float _lastVisibleTime;
        private float _recognitionEnds;
        private bool _wasVisible;
        private bool _followingSearchSighting;

        internal HeistSearch ActiveSearch => _behavior == HEIST_BEHAVIOR.SEARCH && !_followingSearchSighting ? _search : null;
        internal ChaseAIVisualObservation Observation => _perception.CurrentObservation;
        internal string Status => _behavior.ToString();
        internal string DisplayStatus
        {
            get
            {
                if (_preview?.Suspicious == true)
                {
                    return "SUSPICIOUS";
                }
                return ActiveSearch != null && _preview != null ? _preview.Status : Status;
            }
        }

        internal void Setup(HEIST_ROLE role, ChaseAIConfig config, Transform targetTrans, HeistSearchMap searchMap, Vector3[] patrol, GameObject markerObj, Action<Vector3> report, Action capture, bool useObservedMotion = false)
        {
            _role = role;
            _config = config;
            _patrol = patrol;
            _markerObj = markerObj;
            _report = report;
            _capture = capture;
            _baseYaw = transform.eulerAngles.y;
            _memory = new ChaseAIMemory();

            Transform eyeTrans = new GameObject("Eye").transform;
            eyeTrans.SetParent(transform, false);
            eyeTrans.localPosition = Vector3.up * 0.78f;
            _perception = gameObject.AddComponent<ChaseAIPerception>();
            _perception.ConfigurePrototype(config, eyeTrans, HeistMap.OBSTACLES, targetTrans);
            if (role != HEIST_ROLE.CAMERA)
            {
                NavMeshAgent agent = gameObject.AddComponent<NavMeshAgent>();
                agent.radius = 0.40f;
                agent.height = 1.4f;
                _movement = gameObject.AddComponent<ChaseAIMovement>();
                _movement.ConfigureConfig(config);
            }
            if (role == HEIST_ROLE.GUARD || role == HEIST_ROLE.POLICE)
            {
                _search = new HeistSearch(searchMap, useObservedMotion);
                if (useObservedMotion)
                {
                    _preview = new PreviewSearchBehavior(config, _movement, GetComponent<NavMeshAgent>(), eyeTrans, _search);
                }
                _perception.NoiseDetected += OnNoiseDetectedActioned;
            }
        }

        internal void InvestigateReport(Vector3 position)
        {
            BeginSearch(position, Vector3.zero);
            _searchEnds = Time.time + 13f;
        }

        internal void Tick(float deltaTime)
        {
            if (_markerObj != null && _markerObj.activeSelf && Time.time >= _markerEnds)
            {
                _markerObj.SetActive(false);
            }

            if (_role == HEIST_ROLE.CAMERA)
            {
                transform.rotation = Quaternion.Euler(0f, _baseYaw + Mathf.Sin(Time.time * 0.85f) * 33f, 0f);
            }

            ChaseAIVisualObservation observation = _perception.UpdatePerception(deltaTime);
            if (_role == HEIST_ROLE.CAMERA || _role == HEIST_ROLE.CIVILIAN)
            {
                UpdateWitness(observation, deltaTime);
                return;
            }

            bool wasChasing = _behavior == HEIST_BEHAVIOR.CHASE;
            bool searching = _behavior == HEIST_BEHAVIOR.SEARCH;
            bool reacquired = false;
            bool lostSearchSighting = false;
            if (_preview != null)
            {
                UpdateObservedMotion(observation);
                reacquired = searching && observation.HasLineOfSight && Time.time < _recognitionEnds && (observation.VisiblePosition - _perception.EyeTrans.position).sqrMagnitude <= RECOGNITION_DISTANCE * RECOGNITION_DISTANCE;
                lostSearchSighting = _followingSearchSighting && !observation.HasLineOfSight;
                _followingSearchSighting = false;
                if (!wasChasing && !reacquired && _preview.ReactToSight(observation, deltaTime, searching))
                {
                    _followingSearchSighting = searching;
                    if (searching)
                    {
                        _markerObj.SetActive(false);
                    }
                    return;
                }
            }
            // A fresh sighting starts a new sequence of observed movement samples.
            if (observation.HasLineOfSight && !wasChasing && observation.State == CHASE_AI_VISUAL_STATE.CONFIRMED)
            {
                _memory.Clear();
            }
            _memory.RecordVisualEvidence(observation, Time.time, _config.VisualEvidenceDuration, wasChasing || reacquired);
            if (reacquired || (observation.HasLineOfSight && wasChasing) || observation.State == CHASE_AI_VISUAL_STATE.CONFIRMED)
            {
                if (_preview != null)
                {
                    _recognitionEnds = Time.time + RECOGNITION_TIME;
                    _preview.StopReactingToSight();
                    _movement.RotateTowardsDirection(observation.VisiblePosition - _movement.Position, _config.AngularSpeed, deltaTime);
                }
                UpdateChase(observation);
                return;
            }

            if (wasChasing || lostSearchSighting)
            {
                Vector3 direction = _memory.LastSeenMovementDirection;
                float? observedSpeed = null;
                if (_preview != null)
                {
                    _lastSeen = _lastVisiblePosition;
                    direction = Vector3.zero;
                    if (Time.time - _motionEstimateTime <= MOTION_MEMORY_TIME)
                    {
                        observedSpeed = _observedVelocity.magnitude;
                        direction = _observedVelocity.normalized;
                    }
                }
                BeginSearch(_lastSeen, direction, observedSpeed);
                _markerObj.transform.position = new Vector3(_lastSeen.x, 0.075f, _lastSeen.z);
                _markerObj.SetActive(true);
                _markerEnds = Time.time + 5f;
            }

            if (_behavior == HEIST_BEHAVIOR.SEARCH)
            {
                UpdateSearch(deltaTime, observation.HasLineOfSight);
                return;
            }
            UpdatePatrol(deltaTime);
            _preview?.FaceMovement(deltaTime);
        }

        private void UpdateWitness(ChaseAIVisualObservation observation, float deltaTime)
        {
            if (_canReport && observation.State == CHASE_AI_VISUAL_STATE.CONFIRMED)
            {
                _reportPosition = observation.VisiblePosition;
                if (_behavior != HEIST_BEHAVIOR.REPORT)
                {
                    _behavior = HEIST_BEHAVIOR.REPORT;
                    _reportAt = Time.time + (_role == HEIST_ROLE.CAMERA ? 0.5f : 2f);
                    if (_movement != null)
                    {
                        _movement.SetSpeed(3.65f);
                        _movement.TrySetDestination(_patrol[1]);
                    }
                }
            }
            if (_behavior == HEIST_BEHAVIOR.REPORT)
            {
                _movement?.UpdateMovement(deltaTime);
                if (Time.time >= _reportAt)
                {
                    _report(_reportPosition);
                    _behavior = HEIST_BEHAVIOR.PATROL;
                    _canReport = false;
                    _movement?.SetSpeed(_config.WalkSpeed);
                }
            }
            else if (_role == HEIST_ROLE.CIVILIAN)
            {
                UpdatePatrol(deltaTime);
            }
        }

        private void UpdateChase(ChaseAIVisualObservation observation)
        {
            bool enteringChase = _behavior != HEIST_BEHAVIOR.CHASE;
            if (enteringChase)
            {
                _behavior = HEIST_BEHAVIOR.CHASE;
                _nextDestination = 0f;
            }
            _markerObj.SetActive(false);
            _lastSeen = _memory.VisualEvidence.Position;
            if (observation.CanAttackTarget)
            {
                _capture();
                return;
            }
            if (Time.time >= _nextDestination)
            {
                _movement.SetSpeed(_role == HEIST_ROLE.POLICE ? _config.ChaseSpeed + 0.3f : _config.ChaseSpeed);
                Vector3 destination = _lastSeen;
                if (_preview != null)
                {
                    // The preview sight target is above the NavMesh sampling radius.
                    destination.y = _movement.Position.y;
                }
                if (_preview == null || enteringChase || !_movement.HasDestination || (destination - _movement.CurrentDestination).sqrMagnitude >= _config.ChaseDestinationUpdateDistance * _config.ChaseDestinationUpdateDistance)
                {
                    if (_movement.TrySetDestination(destination) != CHASE_AI_MOVE_REQUEST_RESULT.ACCEPTED && enteringChase && _preview != null)
                    {
                        _movement.Stop();
                    }
                }
                _nextDestination = Time.time + _config.ChaseRepathInterval;
            }
        }

        private void UpdateObservedMotion(ChaseAIVisualObservation observation)
        {
            if (observation.HasLineOfSight)
            {
                if (!_wasVisible)
                {
                    _motionSamplePosition = observation.VisiblePosition;
                    _motionSampleTime = Time.time;
                    _observedStillTime = 0f;
                }
                if (Time.time - _motionSampleTime >= MOTION_SAMPLE_INTERVAL)
                {
                    RecordMotionSample(observation.VisiblePosition, Time.time);
                }
                _lastVisiblePosition = observation.VisiblePosition;
                _lastVisibleTime = Time.time;
            }
            else if (_wasVisible && _lastVisibleTime - _motionSampleTime >= 0.05f)
            {
                RecordMotionSample(_lastVisiblePosition, _lastVisibleTime);
            }
            _wasVisible = observation.HasLineOfSight;
        }

        private void RecordMotionSample(Vector3 position, float sampleTime)
        {
            float elapsed = sampleTime - _motionSampleTime;
            Vector3 velocity = (position - _motionSamplePosition) / elapsed;
            velocity.y = 0f;
            _motionSamplePosition = position;
            _motionSampleTime = sampleTime;
            if (velocity.sqrMagnitude < STOP_SPEED_SQUARED)
            {
                _observedStillTime += elapsed;
                if (_observedStillTime < STOP_CONFIRM_TIME)
                {
                    return;
                }
                _observedVelocity = Vector3.zero;
            }
            else
            {
                _observedStillTime = 0f;
                bool continuesMovement = sampleTime - _motionEstimateTime <= MOTION_MEMORY_TIME && Vector3.Dot(_observedVelocity, velocity) > 0f;
                _observedVelocity = continuesMovement ? Vector3.Lerp(_observedVelocity, velocity, 0.75f) : velocity;
            }
            _motionEstimateTime = sampleTime;
        }

        private void BeginSearch(Vector3 position, Vector3 direction, float? observedSpeed = null)
        {
            _behavior = HEIST_BEHAVIOR.SEARCH;
            _search.Begin(position, direction, observedSpeed);
            _nextSpread = Time.time;
            if (_preview != null)
            {
                _preview.Begin(position, direction);
                return;
            }
            _movement.Stop();
            _movement.SetSpeed(_config.EvidenceApproachSpeed);
            _nextDestination = Time.time;
            _searchEnds = Time.time + 10f;
        }

        private void UpdateSearch(float deltaTime, bool hasLineOfSight)
        {
            bool finished = _preview == null && Time.time >= _searchEnds;
            if (!finished && Time.time >= _nextSpread)
            {
                _search.UpdateWeights(_perception.EyeTrans.position, transform.forward, _config, !hasLineOfSight);
                _nextSpread = Time.time + (_preview != null ? 0.10f : 0.35f);
            }
            if (finished || (_preview != null && !_preview.Tick(deltaTime, hasLineOfSight)))
            {
                _movement.Stop();
                _movement.SetSpeed(_config.WalkSpeed);
                _behavior = HEIST_BEHAVIOR.PATROL;
                _rest = 0f;
                return;
            }
            if (_preview != null)
            {
                return;
            }
            CHASE_AI_MOVE_STATUS moveStatus = _movement.UpdateMovement(deltaTime);
            if (Time.time >= _nextDestination)
            {
                if (!_search.TryMove(_movement) && moveStatus != CHASE_AI_MOVE_STATUS.MOVING)
                {
                    _movement.Stop();
                    transform.Rotate(0f, 52f, 0f);
                }
                _nextDestination = Time.time + 1.05f;
            }
        }

        private void UpdatePatrol(float deltaTime)
        {
            if (_movement.UpdateMovement(deltaTime) == CHASE_AI_MOVE_STATUS.MOVING || Time.time < _rest)
            {
                return;
            }
            _patrolIndex = (_patrolIndex + 1) % _patrol.Length;
            _movement.SetSpeed(_role == HEIST_ROLE.CIVILIAN ? 1.3f : _config.WalkSpeed);
            bool moved = _movement.TrySetDestination(_patrol[_patrolIndex]) == CHASE_AI_MOVE_REQUEST_RESULT.ACCEPTED;
            _rest = Time.time + (moved && _role == HEIST_ROLE.CIVILIAN ? 3.4f : 0.7f);
        }

        private void OnNoiseDetectedActioned(ChaseAIAudioObservation observation)
        {
            if (_behavior == HEIST_BEHAVIOR.CHASE || Time.time < _nextNoise || observation.PerceivedIntensity < 0.18f)
            {
                return;
            }

            _nextNoise = Time.time + 0.55f;
            if (_behavior == HEIST_BEHAVIOR.SEARCH)
            {
                _search.AddEvidence(observation.NoiseData.Position, observation.PerceivedIntensity * 0.6f);
                _preview?.Hear(observation.NoiseData.Position, observation.PerceivedIntensity);
                _nextDestination = Time.time;
            }
            else
            {
                BeginSearch(observation.NoiseData.Position, Vector3.zero);
            }
        }
    }
}
