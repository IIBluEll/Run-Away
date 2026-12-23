using System.Collections.Generic;
using UnityEngine;

namespace RunAway.AI
{
    internal static class HeistIncidentIds
    {
        private static int s_nextIncidentId = 1;
        private static int s_nextClueId = 1;

        public static void Reset()
        {
            s_nextIncidentId = 1;
            s_nextClueId = 1;
        }

        public static int NextIncidentId() => s_nextIncidentId++;
        public static int NextClueId() => s_nextClueId++;
    }

    internal enum CLUE_CATEGORY
    {
        VISUAL,
        AUDIO,
        ENVIRONMENT,
        TRANSMITTED
    }

    internal enum CLUE_KIND
    {
        INTRUDER_SIGHTING,
        SUSPICIOUS_GLIMPSE,
        OPEN_DRAWER,
        DISPLACED_OBJECT,
        RUNNING_NOISE,
        WEAK_NOISE,
        DECOY_NOISE,
        MISSING_VALUABLE,
        PANICKED_CIVILIAN,
        RADIO_REPORT
    }

    internal sealed class HeistClue
    {
        public int ClueId { get; }
        public int RootIncidentId { get; }
        public int SourceObserverId { get; }
        public int TargetObjectId { get; }
        public int ObjectRevision { get; }
        public CLUE_CATEGORY Category { get; }
        public CLUE_KIND Kind { get; }
        public Vector3 Position { get; set; }
        public Vector3 InspectDestination { get; set; }
        public Vector3 Direction { get; set; }
        public int SectionId { get; set; }
        public float OccurredTime { get; set; }
        public float ReceivedTime { get; set; }
        public float Duration { get; }
        public float ExpireTime => OccurredTime + Duration;
        public float Strength { get; set; }
        public float RoleFit { get; }
        public float SuspicionDelta { get; }
        public bool IsStrongEvidence { get; }
        public bool IsInvestigated { get; set; }
        public string Label { get; }

        public HeistClue(
            int clueId,
            int rootIncidentId,
            int sourceObserverId,
            int targetObjectId,
            int objectRevision,
            CLUE_CATEGORY category,
            CLUE_KIND kind,
            Vector3 position,
            Vector3 inspectDestination,
            Vector3 direction,
            int sectionId,
            float occurredTime,
            float receivedTime,
            float duration,
            float strength,
            float roleFit,
            float suspicionDelta,
            bool isStrongEvidence,
            string label)
        {
            ClueId = clueId;
            RootIncidentId = rootIncidentId;
            SourceObserverId = sourceObserverId;
            TargetObjectId = targetObjectId;
            ObjectRevision = objectRevision;
            Category = category;
            Kind = kind;
            Position = position;
            InspectDestination = inspectDestination;
            Direction = direction;
            SectionId = sectionId;
            OccurredTime = occurredTime;
            ReceivedTime = receivedTime;
            Duration = Mathf.Max(0.2f, duration);
            Strength = Mathf.Clamp01(strength);
            RoleFit = Mathf.Clamp01(roleFit);
            SuspicionDelta = Mathf.Max(0f, suspicionDelta);
            IsStrongEvidence = isStrongEvidence;
            Label = label;
        }

        public bool IsValid(float now) => now <= ExpireTime;

        public float GetFreshness(float now)
        {
            if (now > ExpireTime)
            {
                return 0f;
            }
            return Mathf.Clamp01(1f - Mathf.Max(0f, now - OccurredTime) / Duration);
        }
    }

    internal sealed class NpcClueMemory
    {
        private const float CONTINUOUS_FOOTSTEP_WINDOW = 2.0f;

        private readonly List<HeistClue> _clues = new();
        private readonly HashSet<(int ObjectId, CLUE_KIND Kind, int Revision)> _observedObjectTraces = new();
        private readonly Dictionary<int, float> _suspicionAppliedByIncident = new();
        private readonly HashSet<int> _strongEvidenceIncidents = new();
        private readonly float[] _sectionHazard;

        private HeistClue _activeFootstepBundle;
        private GameObject _footstepSourceObj;

        public IReadOnlyList<HeistClue> Clues => _clues;
        public int DistinctStrongEvidenceCount => _strongEvidenceIncidents.Count;
        public float LastNewClueTime { get; private set; } = float.NegativeInfinity;
        public HeistClue LatestClue { get; private set; }

        public NpcClueMemory(int sectionCount)
        {
            _sectionHazard = new float[Mathf.Max(1, sectionCount)];
        }

        public float GetSectionHazard(int sectionId)
        {
            return sectionId >= 0 && sectionId < _sectionHazard.Length ? _sectionHazard[sectionId] : 0f;
        }

        public void BoostSectionHazard(int sectionId, float amount)
        {
            if (sectionId >= 0 && sectionId < _sectionHazard.Length)
            {
                _sectionHazard[sectionId] = Mathf.Clamp01(_sectionHazard[sectionId] + amount);
            }
        }

        public void PurgeExpired(float now, float deltaTime)
        {
            for (int i = _clues.Count - 1; i >= 0; i--)
            {
                if (!_clues[i].IsValid(now))
                {
                    if (_clues[i] == _activeFootstepBundle)
                    {
                        _activeFootstepBundle = null;
                        _footstepSourceObj = null;
                    }
                    _clues.RemoveAt(i);
                }
            }
            for (int s = 0; s < _sectionHazard.Length; s++)
            {
                if (_sectionHazard[s] > 0.1f)
                {
                    _sectionHazard[s] = Mathf.Max(0.1f, _sectionHazard[s] - deltaTime * 0.008f);
                }
            }
        }

        public bool HasObservedObjectTrace(int objectId, CLUE_KIND kind, int revision)
        {
            return _observedObjectTraces.Contains((objectId, kind, revision));
        }

        public HeistClue TryRegisterEnvironmentTrace(
            int observerId,
            EvidenceObject evidenceObj,
            CLUE_KIND kind,
            int revision,
            int incidentId,
            float now,
            out float suspicionGain)
        {
            suspicionGain = 0f;
            var traceKey = (evidenceObj.ObjectId, kind, revision);
            if (!_observedObjectTraces.Add(traceKey))
            {
                return null;
            }

            bool isMissingLoot = kind == CLUE_KIND.MISSING_VALUABLE;
            float strength = isMissingLoot ? 0.90f : 0.40f;
            float roleFit = isMissingLoot ? 1.00f : 0.60f;
            float delta = isMissingLoot ? 35f : 10f;
            float duration = isMissingLoot ? 35f : 20f;
            string label = isMissingLoot ? $"Missing loot ({evidenceObj.Label})" : $"Open drawer ({evidenceObj.Label})";

            HeistClue clue = new(
                HeistIncidentIds.NextClueId(),
                incidentId,
                observerId,
                evidenceObj.ObjectId,
                revision,
                CLUE_CATEGORY.ENVIRONMENT,
                kind,
                evidenceObj.ObservePosition,
                evidenceObj.InspectStandPosition,
                Vector3.zero,
                evidenceObj.SectionId,
                now,
                now,
                duration,
                strength,
                roleFit,
                delta,
                isMissingLoot,
                label);

            suspicionGain = ApplyIncidentSuspicion(clue);
            BoostSectionHazard(evidenceObj.SectionId, isMissingLoot ? 0.55f : 0.25f);
            AddClue(clue, now);
            return clue;
        }

        public HeistClue RegisterAudioClue(
            int observerId,
            CLUE_KIND kind,
            NoiseData noise,
            int sectionId,
            float perceivedIntensity,
            float duration,
            float now,
            out float suspicionGain)
        {
            suspicionGain = 0f;
            Vector3 position = noise.Position;
            bool isFootstep = noise.NoiseType == NOISE_TYPE.RUN || noise.NoiseType == NOISE_TYPE.FOOTSTEP;

            if (isFootstep && noise.SourceObj != null &&
                _activeFootstepBundle != null &&
                _footstepSourceObj == noise.SourceObj && _activeFootstepBundle.Kind == kind &&
                now - _activeFootstepBundle.OccurredTime <= CONTINUOUS_FOOTSTEP_WINDOW)
            {
                Vector3 moveDelta = position - _activeFootstepBundle.Position;
                moveDelta.y = 0f;
                if (moveDelta.sqrMagnitude > 0.01f)
                {
                    _activeFootstepBundle.Direction = moveDelta.normalized;
                }
                _activeFootstepBundle.Position = position;
                _activeFootstepBundle.InspectDestination = position;
                _activeFootstepBundle.SectionId = sectionId;
                _activeFootstepBundle.OccurredTime = now;
                _activeFootstepBundle.ReceivedTime = now;
                if (kind == CLUE_KIND.RUNNING_NOISE)
                {
                    _activeFootstepBundle.Strength = Mathf.Max(_activeFootstepBundle.Strength, Mathf.Clamp(0.45f + perceivedIntensity * 0.5f, 0.45f, 0.88f));
                }
                _activeFootstepBundle.IsInvestigated = false;
                LatestClue = _activeFootstepBundle;
                LastNewClueTime = now;
                if (kind == CLUE_KIND.RUNNING_NOISE)
                {
                    BoostSectionHazard(sectionId, 0.12f);
                }
                return _activeFootstepBundle;
            }

            int incidentId = noise.IncidentId > 0 ? noise.IncidentId : HeistIncidentIds.NextIncidentId();
            float strength;
            float delta;
            bool strong = false;
            string label;
            switch (kind)
            {
                case CLUE_KIND.PANICKED_CIVILIAN:
                    strength = 0.95f;
                    delta = 60f;
                    strong = true;
                    label = "Civilian scream";
                    break;
                case CLUE_KIND.DECOY_NOISE:
                    strength = Mathf.Clamp(0.55f + perceivedIntensity * 0.4f, 0.55f, 0.90f);
                    delta = 20f;
                    label = "Loud impact noise";
                    break;
                case CLUE_KIND.RUNNING_NOISE:
                    strength = Mathf.Clamp(0.45f + perceivedIntensity * 0.5f, 0.50f, 0.85f);
                    delta = 20f;
                    label = "Running footsteps";
                    break;
                default:
                    strength = Mathf.Clamp(0.22f + perceivedIntensity * 0.4f, 0.22f, 0.48f);
                    delta = 0f;
                    label = noise.NoiseType == NOISE_TYPE.FOOTSTEP ? "Walking footsteps" : "Faint sound";
                    break;
            }

            HeistClue clue = new(
                HeistIncidentIds.NextClueId(),
                incidentId,
                observerId,
                -1,
                0,
                CLUE_CATEGORY.AUDIO,
                kind,
                position,
                position,
                Vector3.zero,
                sectionId,
                now,
                now,
                duration,
                strength,
                0.80f,
                delta,
                strong,
                label);

            if (isFootstep)
            {
                _activeFootstepBundle = clue;
                _footstepSourceObj = noise.SourceObj;
            }
            suspicionGain = ApplyIncidentSuspicion(clue);
            BoostSectionHazard(sectionId, strong ? 0.65f : 0.20f);
            AddClue(clue, now);
            return clue;
        }

        public HeistClue RegisterPanickedCivilianSighting(
            int observerId,
            int civilianId,
            int incidentId,
            Vector3 position,
            int sectionId,
            float now,
            out float suspicionGain)
        {
            suspicionGain = 0f;
            for (int i = 0; i < _clues.Count; i++)
            {
                if (_clues[i].RootIncidentId == incidentId && _clues[i].Kind == CLUE_KIND.PANICKED_CIVILIAN && _clues[i].Category == CLUE_CATEGORY.VISUAL)
                {
                    return null;
                }
            }

            HeistClue clue = new(
                HeistIncidentIds.NextClueId(),
                incidentId,
                observerId,
                civilianId,
                1,
                CLUE_CATEGORY.VISUAL,
                CLUE_KIND.PANICKED_CIVILIAN,
                position,
                position,
                Vector3.zero,
                sectionId,
                now,
                now,
                25f,
                0.95f,
                0.95f,
                60f,
                true,
                "Panicked resident");

            suspicionGain = ApplyIncidentSuspicion(clue);
            BoostSectionHazard(sectionId, 0.60f);
            AddClue(clue, now);
            return clue;
        }

        public HeistClue ReceiveRadioClue(
            int sourceObserverId,
            int rootIncidentId,
            Vector3 reportedPosition,
            Vector3 reportedDirection,
            int sectionId,
            float originalOccurredTime,
            float now,
            float duration,
            float strength,
            string label,
            out float suspicionGain)
        {
            suspicionGain = 0f;
            // Do not extend clue lifetime by retransmitting the same incident.
            for (int i = 0; i < _clues.Count; i++)
            {
                if (_clues[i].RootIncidentId == rootIncidentId && _clues[i].Category == CLUE_CATEGORY.TRANSMITTED)
                {
                    return _clues[i];
                }
            }
            if (now > originalOccurredTime + duration)
            {
                BoostSectionHazard(sectionId, 0.30f);
                return null;
            }

            HeistClue clue = new(
                HeistIncidentIds.NextClueId(),
                rootIncidentId,
                sourceObserverId,
                -1,
                0,
                CLUE_CATEGORY.TRANSMITTED,
                CLUE_KIND.RADIO_REPORT,
                reportedPosition,
                reportedPosition,
                reportedDirection,
                sectionId,
                originalOccurredTime,
                now,
                duration,
                strength,
                0.95f,
                0f,
                false,
                label);

            BoostSectionHazard(sectionId, 0.55f);
            AddClue(clue, now);
            return clue;
        }

        public HeistClue FindClue(int clueId)
        {
            for (int i = 0; i < _clues.Count; i++)
            {
                if (_clues[i].ClueId == clueId)
                {
                    return _clues[i];
                }
            }
            return null;
        }

        private float ApplyIncidentSuspicion(HeistClue clue)
        {
            if (clue.IsStrongEvidence)
            {
                _strongEvidenceIncidents.Add(clue.RootIncidentId);
            }
            if (clue.SuspicionDelta <= 0f)
            {
                return 0f;
            }
            _suspicionAppliedByIncident.TryGetValue(clue.RootIncidentId, out float previous);
            if (clue.SuspicionDelta <= previous)
            {
                return 0f;
            }
            float diff = clue.SuspicionDelta - previous;
            _suspicionAppliedByIncident[clue.RootIncidentId] = clue.SuspicionDelta;
            return diff;
        }

        private void AddClue(HeistClue clue, float now)
        {
            _clues.Add(clue);
            LatestClue = clue;
            LastNewClueTime = now;
        }
    }
}
