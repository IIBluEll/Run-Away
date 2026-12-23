using UnityEngine;

namespace RunAway.AI
{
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
}
