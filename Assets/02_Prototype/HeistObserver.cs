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

    internal sealed class SecurityCameraAI : IHeistRoleBrain
    {
        private const float REPORT_DELAY = 0.5f;
        private const float REBROADCAST_COOLDOWN = 4.0f;

        private readonly int ACTOR_ID;
        private readonly Transform CAMERA_TRANS;
        private readonly float BASE_YAW;
        private readonly HeistMapTopology TOPOLOGY;
        private readonly PoliceDispatchSystem DISPATCH;
        private readonly HeistDebugLogBuffer LOG_BUFFER;

        private bool _lockingOn;
        private float _reportAt;
        private float _nextAllowedReportAt;
        private Vector3 _sightedPosition;
        private float _sightedTime;

        public int ActorId => ACTOR_ID;
        public HEIST_ROLE Role => HEIST_ROLE.CAMERA;
        public string StateLabel => _lockingOn ? "REPORTING" : "SWEEP";
        public string SubStatusLabel => _lockingOn ? $"LOCKING ({Mathf.Max(0f, _reportAt - Time.time):0.1}s)" : "SCANNING";
        public string AlertStageLabel => _lockingOn ? "CONFIRMED" : "ACTIVE";
        public float SuspicionValue => _lockingOn ? 100f : 0f;
        public HeistSearch ActiveSearch => null;
        public HeistClue LatestClue => null;
        public UtilityDecisionGovernor DecisionGovernor => null;
        public SEARCH_END_REASON LastSearchEndReason => SEARCH_END_REASON.NONE;
        public string ExtraDebugLine => "0.5s delay -> Police dispatch + Guard radio alert";

        public SecurityCameraAI(int actorId, Transform cameraTrans, float baseYaw, HeistMapTopology topology, PoliceDispatchSystem dispatch, HeistDebugLogBuffer logBuffer)
        {
            ACTOR_ID = actorId;
            CAMERA_TRANS = cameraTrans;
            BASE_YAW = baseYaw;
            TOPOLOGY = topology;
            DISPATCH = dispatch;
            LOG_BUFFER = logBuffer;
        }

        public void Tick(ChaseAIVisualObservation observation, float deltaTime)
        {
            float now = Time.time;
            if (!observation.HasLineOfSight)
            {
                CAMERA_TRANS.rotation = Quaternion.Euler(0f, BASE_YAW + Mathf.Sin(now * 0.85f) * 33f, 0f);
            }
            if (observation.State == CHASE_AI_VISUAL_STATE.CONFIRMED && now >= _nextAllowedReportAt)
            {
                _sightedPosition = observation.VisiblePosition;
                _sightedTime = now;
                if (!_lockingOn)
                {
                    _lockingOn = true;
                    _reportAt = now + REPORT_DELAY;
                    LOG_BUFFER?.Record($"CAM#{ACTOR_ID}", "SWEEP", "LOCKING", 0, "Intruder confirmed (0.5s timer)");
                }
            }
            if (_lockingOn && now >= _reportAt)
            {
                _lockingOn = false;
                _nextAllowedReportAt = now + REBROADCAST_COOLDOWN;
                int section = TOPOLOGY.SectionAt(_sightedPosition);
                DISPATCH.ReportFromCamera(ACTOR_ID, _sightedPosition, section, _sightedTime, HeistIncidentIds.NextIncidentId());
                LOG_BUFFER?.Record($"CAM#{ACTOR_ID}", "LOCKING", "REPORTED", 0, $"Dispatched & alerted guard ({TOPOLOGY.GetSectionName(section)})");
            }
        }

        public void OnNoiseHeard(ChaseAIAudioObservation audio)
        {
        }

        public void OnWitnessedTargetHide(AIHidingSpot hidingSpot)
        {
        }

        public void Dispose()
        {
        }
    }

    public sealed class HeistObserver : MonoBehaviour
    {
        private ChaseAIConfig _config;
        private ChaseAIMovement _movement;
        private ChaseAIPerception _perception;
        private NavMeshAgent _agent;
        private Transform _eyeTrans;
        private IHeistRoleBrain _roleBrain;
        private HEIST_ROLE _role;

        internal HEIST_ROLE Role => _roleBrain != null ? _roleBrain.Role : _role;
        internal IHeistRoleBrain RoleBrain => _roleBrain;
        internal ChaseAIConfig Config => _config;
        internal Transform EyeTrans => _eyeTrans;
        internal NavMeshAgent Agent => _agent;
        internal ChaseAIVisualObservation Observation => _perception.CurrentObservation;
        internal HeistSearch ActiveSearch => _roleBrain?.ActiveSearch;
        internal string Status => _roleBrain != null ? _roleBrain.StateLabel : string.Empty;
        internal string DisplayStatus => _roleBrain != null ? _roleBrain.SubStatusLabel : string.Empty;

        internal void SetupRoleBrain(HEIST_ROLE role, ChaseAIConfig config, Transform targetTrans, Func<ChaseAIMovement, ChaseAIPerception, NavMeshAgent, IHeistRoleBrain> brainFactory)
        {
            _role = role;
            _config = config;
            _eyeTrans = new GameObject("Eye").transform;
            _eyeTrans.SetParent(transform, false);
            _eyeTrans.localPosition = Vector3.up * 0.78f;
            _perception = gameObject.AddComponent<ChaseAIPerception>();
            _perception.ConfigurePrototype(config, _eyeTrans, HeistMap.OBSTACLES, targetTrans);
            if (role != HEIST_ROLE.CAMERA)
            {
                _agent = gameObject.AddComponent<NavMeshAgent>();
                _agent.radius = 0.40f;
                _agent.height = 1.4f;
                _movement = gameObject.AddComponent<ChaseAIMovement>();
                _movement.ConfigureConfig(config);
            }
            _roleBrain = brainFactory(_movement, _perception, _agent);
            if (role != HEIST_ROLE.CAMERA)
            {
                _perception.NoiseDetected += OnRoleBrainNoiseDetectedActioned;
            }
        }

        internal void Tick(float deltaTime)
        {
            ChaseAIVisualObservation observation = _perception.UpdatePerception(deltaTime);
            _roleBrain?.Tick(observation, deltaTime);
        }

        internal void NotifyWitnessedTargetHide(AIHidingSpot hidingSpot)
        {
            if (hidingSpot != null && _perception != null && _perception.CurrentObservation.HasLineOfSight)
            {
                _roleBrain?.OnWitnessedTargetHide(hidingSpot);
            }
        }

        private void OnRoleBrainNoiseDetectedActioned(ChaseAIAudioObservation observation)
        {
            _roleBrain?.OnNoiseHeard(observation);
        }

        private void OnDestroy()
        {
            if (_perception != null)
            {
                _perception.NoiseDetected -= OnRoleBrainNoiseDetectedActioned;
            }
            _roleBrain?.Dispose();
        }
    }
}
