using System;
using HideSeek.AI;
using UnityEngine;

namespace RunAway.Prototype
{
    internal sealed class ObservedTargetTracker
    {
        private const float RECOGNITION_TIME = 3.0f;
        private const float RECOGNITION_DISTANCE = 4.0f;
        private const float MOTION_SAMPLE_INTERVAL = 0.10f;
        private const float MOTION_MEMORY_TIME = 0.80f;
        private const float STOP_CONFIRM_TIME = 0.25f;
        private const float STOP_SPEED_SQUARED = 0.04f;
        private const float MARKER_DURATION = 5.0f;

        private readonly GameObject LAST_SEEN_MARKER_OBJ;
        private Vector3 _motionSamplePosition;
        private Vector3 _observedVelocity;
        private float _motionSampleTime;
        private float _motionEstimateTime = float.NegativeInfinity;
        private float _observedStillTime;
        private Vector3 _lastVisiblePosition;
        private float _lastVisibleTime;
        private float _recognitionEndsAt;
        private float _markerEndsAt;
        private float _nextChaseRepathAt;
        private bool _wasVisible;

        public Vector3 LastVisiblePosition => _lastVisiblePosition;
        public Vector3 ObservedDirection => _observedVelocity.sqrMagnitude > 0.01f ? _observedVelocity.normalized : Vector3.zero;

        public ObservedTargetTracker(GameObject lastSeenMarkerObj)
        {
            LAST_SEEN_MARKER_OBJ = lastSeenMarkerObj;
        }

        public void TickObservation(ChaseAIVisualObservation observation, float now)
        {
            if (LAST_SEEN_MARKER_OBJ != null && LAST_SEEN_MARKER_OBJ.activeSelf && now >= _markerEndsAt)
            {
                LAST_SEEN_MARKER_OBJ.SetActive(false);
            }
            if (observation.HasLineOfSight)
            {
                if (!_wasVisible)
                {
                    _motionSamplePosition = observation.VisiblePosition;
                    _motionSampleTime = now;
                    _observedStillTime = 0f;
                }
                if (now - _motionSampleTime >= MOTION_SAMPLE_INTERVAL)
                {
                    RecordMotionSample(observation.VisiblePosition, now);
                }
                _lastVisiblePosition = observation.VisiblePosition;
                _lastVisibleTime = now;
            }
            else if (_wasVisible && _lastVisibleTime - _motionSampleTime >= 0.05f)
            {
                RecordMotionSample(_lastVisiblePosition, _lastVisibleTime);
            }
            _wasVisible = observation.HasLineOfSight;
        }

        public bool CanReacquireImmediately(ChaseAIVisualObservation observation, Vector3 eyePosition, bool isSearching, float now)
        {
            if (!isSearching || !observation.HasLineOfSight || now >= _recognitionEndsAt)
            {
                return false;
            }
            return (observation.VisiblePosition - eyePosition).sqrMagnitude <= RECOGNITION_DISTANCE * RECOGNITION_DISTANCE;
        }

        public void RefreshRecognitionWindow(float now)
        {
            _recognitionEndsAt = now + RECOGNITION_TIME;
        }

        public void ResetRepathTimer()
        {
            _nextChaseRepathAt = 0f;
        }

        public void HideMarker()
        {
            if (LAST_SEEN_MARKER_OBJ != null)
            {
                LAST_SEEN_MARKER_OBJ.SetActive(false);
            }
        }

        public void ShowMarker(Vector3 position, float now)
        {
            if (LAST_SEEN_MARKER_OBJ == null)
            {
                return;
            }
            LAST_SEEN_MARKER_OBJ.transform.position = new Vector3(position.x, 0.075f, position.z);
            LAST_SEEN_MARKER_OBJ.SetActive(true);
            _markerEndsAt = now + MARKER_DURATION;
        }

        public void GetPredictionSeed(float now, out Vector3 lastSeenPosition, out Vector3 direction, out float? observedSpeed)
        {
            lastSeenPosition = _lastVisiblePosition;
            direction = Vector3.zero;
            observedSpeed = null;
            if (now - _motionEstimateTime <= MOTION_MEMORY_TIME)
            {
                observedSpeed = _observedVelocity.magnitude;
                direction = _observedVelocity.normalized;
            }
        }

        public void ExecuteChaseStep(ChaseAIVisualObservation observation, ChaseAIMovement movement, ChaseAIConfig config, float chaseSpeed, bool entering, float now, Action onCapture)
        {
            HideMarker();
            if (observation.CanAttackTarget)
            {
                onCapture?.Invoke();
                return;
            }
            if (now < _nextChaseRepathAt)
            {
                return;
            }
            movement.SetSpeed(chaseSpeed);
            Vector3 destination = observation.VisiblePosition;
            destination.y = movement.Position.y;
            float minUpdateSq = config.ChaseDestinationUpdateDistance * config.ChaseDestinationUpdateDistance;
            if (entering || !movement.HasDestination || (destination - movement.CurrentDestination).sqrMagnitude >= minUpdateSq)
            {
                if (movement.TrySetDestination(destination) != CHASE_AI_MOVE_REQUEST_RESULT.ACCEPTED && entering)
                {
                    movement.Stop();
                }
            }
            _nextChaseRepathAt = now + config.ChaseRepathInterval;
        }

        private void RecordMotionSample(Vector3 position, float sampleTime)
        {
            float elapsed = sampleTime - _motionSampleTime;
            if (elapsed <= 0.0001f)
            {
                return;
            }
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
                bool continues = sampleTime - _motionEstimateTime <= MOTION_MEMORY_TIME && Vector3.Dot(_observedVelocity, velocity) > 0f;
                _observedVelocity = continues ? Vector3.Lerp(_observedVelocity, velocity, 0.75f) : velocity;
            }
            _motionEstimateTime = sampleTime;
        }
    }
}
