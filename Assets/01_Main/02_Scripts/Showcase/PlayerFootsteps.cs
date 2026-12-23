using RunAway.AI;
using UnityEngine;

namespace RunAway.Showcase
{
    internal sealed class PlayerFootsteps
    {
        private const float WALK_RADIUS = 2.6f;
        private const float RUN_RADIUS = 10f;
        private const float WALK_INTERVAL = 0.65f;
        private const float RUN_INTERVAL = 0.35f;

        private float _nextStepAt;
        private bool _wasRunning;

        public void Reset()
        {
            _nextStepAt = 0f;
            _wasRunning = false;
        }

        public void Tick(GameObject sourceObj, Vector3 previousPosition, bool running)
        {
            Vector3 position = sourceObj.transform.position;
            Vector3 travel = position - previousPosition;
            travel.y = 0f;
            if (travel.sqrMagnitude <= 0.000001f)
            {
                _wasRunning = false;
                return;
            }

            float now = Time.time;
            if (now >= _nextStepAt || (running && !_wasRunning))
            {
                NoiseProvider.Emit(new NoiseData(position, running ? RUN_RADIUS : WALK_RADIUS, running ? 1f : 0.38f, running ? NOISE_TYPE.RUN : NOISE_TYPE.FOOTSTEP, now, sourceObj));
                _nextStepAt = now + (running ? RUN_INTERVAL : WALK_INTERVAL);
            }
            _wasRunning = running;
        }
    }
}
