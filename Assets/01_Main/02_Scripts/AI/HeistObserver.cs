using System;
using UnityEngine;
using UnityEngine.AI;

namespace RunAway.AI
{
    internal enum HEIST_ROLE
    {
        GUARD,
        CIVILIAN,
        CAMERA,
        POLICE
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

        internal void SetupRoleBrain(HEIST_ROLE role, ChaseAIConfig config, Transform targetTrans, LayerMask obstacleMask, Func<ChaseAIMovement, ChaseAIPerception, NavMeshAgent, IHeistRoleBrain> brainFactory)
        {
            _role = role;
            _config = config;
            _eyeTrans = new GameObject("Eye").transform;
            _eyeTrans.SetParent(transform, false);
            _eyeTrans.localPosition = Vector3.up * 0.78f;
            _perception = gameObject.AddComponent<ChaseAIPerception>();
            _perception.Configure(config, _eyeTrans, obstacleMask, targetTrans);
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

        internal void SetTarget(Transform targetTrans)
        {
            _perception.SetTarget(targetTrans);
        }

        internal void NotifyWitnessedTargetHide(AIHidingSpot hidingSpot)
        {
            if (hidingSpot != null && _perception != null && _perception.CanSeeTarget())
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
