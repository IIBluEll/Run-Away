using System;
using UnityEngine;

namespace RunAway.AI
{
    internal enum DISPATCH_STATE
    {
        NONE,
        DISPATCHED,
        ON_SITE
    }

    internal readonly struct RadioAlertMessage
    {
        public int SenderId { get; }
        public HEIST_ROLE SenderRole { get; }
        public int IncidentId { get; }
        public Vector3 Position { get; }
        public Vector3 Direction { get; }
        public int SectionId { get; }
        public float OccurredTime { get; }
        public bool IsDirectSighting { get; }
        public bool ConfirmsIntrusion { get; }
        public string Summary { get; }

        public RadioAlertMessage(
            int senderId,
            HEIST_ROLE senderRole,
            int incidentId,
            Vector3 position,
            Vector3 direction,
            int sectionId,
            float occurredTime,
            bool isDirectSighting,
            bool confirmsIntrusion,
            string summary)
        {
            SenderId = senderId;
            SenderRole = senderRole;
            IncidentId = incidentId;
            Position = position;
            Direction = direction;
            SectionId = sectionId;
            OccurredTime = occurredTime;
            IsDirectSighting = isDirectSighting;
            ConfirmsIntrusion = confirmsIntrusion;
            Summary = summary;
        }
    }

    internal sealed class PoliceDispatchSystem
    {
        private readonly float _arrivalDelay;

        public DISPATCH_STATE State { get; private set; } = DISPATCH_STATE.NONE;
        public float ArrivalTime { get; private set; }
        public int InitialSectionId { get; private set; } = -1;
        public Vector3 InitialPosition { get; private set; }
        public float InitialReportTime { get; private set; }
        public string InitialSourceSummary { get; private set; } = string.Empty;

        public int LatestSectionId { get; private set; } = -1;
        public Vector3 LatestPosition { get; private set; }
        public Vector3 LatestDirection { get; private set; }
        public float LatestOccurredTime { get; private set; }
        public int LatestIncidentId { get; private set; }
        public string LatestSourceSummary { get; private set; } = string.Empty;

        public event Action<RadioAlertMessage> GuardRadioBroadcast;
        public event Action<RadioAlertMessage> PoliceRadioBroadcast;

        public float RemainingArrivalTime =>
            State == DISPATCH_STATE.DISPATCHED ? Mathf.Max(0f, ArrivalTime - Time.time) : -1f;

        public PoliceDispatchSystem(float arrivalDelay)
        {
            _arrivalDelay = Mathf.Max(1f, arrivalDelay);
        }

        public bool ShouldSpawnPolice(float now)
        {
            return State == DISPATCH_STATE.DISPATCHED && now >= ArrivalTime;
        }

        public void MarkPoliceArrived()
        {
            if (State == DISPATCH_STATE.DISPATCHED)
            {
                State = DISPATCH_STATE.ON_SITE;
            }
        }

        public void ReportFromGuard(
            int guardId,
            Vector3 position,
            Vector3 direction,
            int sectionId,
            float occurredTime,
            bool isDirectSighting,
            int incidentId)
        {
            int id = incidentId > 0 ? incidentId : HeistIncidentIds.NextIncidentId();
            string summary = isDirectSighting ? "Guard sighting" : "Guard confirmed trace";
            AcceptOrMergeDispatch(position, direction, sectionId, occurredTime, id, summary);

            RadioAlertMessage radio = new(
                guardId,
                HEIST_ROLE.GUARD,
                id,
                position,
                direction,
                sectionId,
                occurredTime,
                isDirectSighting,
                true,
                summary);
            PoliceRadioBroadcast?.Invoke(radio);
        }

        public void ReportFromCivilian(
            int civilianId,
            Vector3 position,
            int sectionId,
            float occurredTime,
            int incidentId)
        {
            int id = incidentId > 0 ? incidentId : HeistIncidentIds.NextIncidentId();
            AcceptOrMergeDispatch(position, Vector3.zero, sectionId, occurredTime, id, "Resident 911 call");

            RadioAlertMessage radio = new(
                civilianId,
                HEIST_ROLE.CIVILIAN,
                id,
                position,
                Vector3.zero,
                sectionId,
                occurredTime,
                false,
                true,
                "Dispatch: Resident call");
            PoliceRadioBroadcast?.Invoke(radio);
        }

        public void ReportFromCamera(
            int cameraId,
            Vector3 sightedPosition,
            int sectionId,
            float occurredTime,
            int incidentId)
        {
            int id = incidentId > 0 ? incidentId : HeistIncidentIds.NextIncidentId();
            AcceptOrMergeDispatch(sightedPosition, Vector3.zero, sectionId, occurredTime, id, "CCTV confirmed intruder");

            // Per confirmed specification: CCTV dispatches police AND alerts on-site guards via security radio, confirming intrusion.
            RadioAlertMessage alert = new(
                cameraId,
                HEIST_ROLE.CAMERA,
                id,
                sightedPosition,
                Vector3.zero,
                sectionId,
                occurredTime,
                true,
                true,
                "CCTV alert");
            GuardRadioBroadcast?.Invoke(alert);
            PoliceRadioBroadcast?.Invoke(alert);
        }

        public void ReportFromPolice(
            int officerId,
            Vector3 sightedPosition,
            Vector3 direction,
            int sectionId,
            float occurredTime,
            int incidentId)
        {
            int id = incidentId > 0 ? incidentId : HeistIncidentIds.NextIncidentId();
            AcceptOrMergeDispatch(sightedPosition, direction, sectionId, occurredTime, id, "Officer sighting");

            RadioAlertMessage radio = new(
                officerId,
                HEIST_ROLE.POLICE,
                id,
                sightedPosition,
                direction,
                sectionId,
                occurredTime,
                true,
                true,
                "Police radio sighting");
            PoliceRadioBroadcast?.Invoke(radio);
            GuardRadioBroadcast?.Invoke(radio);
        }

        private void AcceptOrMergeDispatch(
            Vector3 position,
            Vector3 direction,
            int sectionId,
            float occurredTime,
            int incidentId,
            string summary)
        {
            if (State == DISPATCH_STATE.NONE)
            {
                State = DISPATCH_STATE.DISPATCHED;
                ArrivalTime = Time.time + _arrivalDelay;
                InitialPosition = position;
                InitialSectionId = sectionId;
                InitialReportTime = Time.time;
                InitialSourceSummary = summary;
            }

            if (occurredTime >= LatestOccurredTime)
            {
                LatestPosition = position;
                LatestDirection = direction;
                LatestSectionId = sectionId;
                LatestOccurredTime = occurredTime;
                LatestIncidentId = incidentId;
                LatestSourceSummary = summary;
            }
        }
    }
}
