using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace RunAway.AI
{
    internal enum ROOM_SEARCH_STATUS
    {
        UNSEARCHED,
        IN_PROGRESS,
        CLEARED,
        DEFERRED
    }

    internal sealed class RoomCheckPointState
    {
        public HeistRoomCheckPoint Definition { get; }
        public bool IsCleared { get; set; }
        public bool IsBlocked { get; set; }
        public float LastCheckedTime { get; set; } = float.NegativeInfinity;
        public int CheckedByOfficerId { get; set; } = -1;

        public RoomCheckPointState(HeistRoomCheckPoint definition)
        {
            Definition = definition;
        }
    }

    internal sealed class RoomSearchRecord
    {
        private readonly List<RoomCheckPointState> CHECK_POINTS = new();

        public int SectionId { get; }
        public string RoomName { get; }
        public ROOM_SEARCH_STATUS Status { get; set; } = ROOM_SEARCH_STATUS.UNSEARCHED;
        public int AssignedOfficerId { get; set; } = -1;
        public float LastClearedTime { get; set; } = float.NegativeInfinity;
        public float DeferredRetryAfter { get; set; }
        public float LastClueTime { get; set; } = float.NegativeInfinity;
        public IReadOnlyList<RoomCheckPointState> CheckPoints => CHECK_POINTS;
        public int TotalPoints => CHECK_POINTS.Count;

        public int UncheckedPoints
        {
            get
            {
                int count = 0;
                for (int i = 0; i < CHECK_POINTS.Count; i++)
                {
                    if (!CHECK_POINTS[i].IsCleared)
                    {
                        count++;
                    }
                }
                return count;
            }
        }

        public RoomSearchRecord(HeistSectionInfo section)
        {
            SectionId = section.Id;
            RoomName = section.Name;
            for (int i = 0; i < section.MandatoryCheckPoints.Count; i++)
            {
                CHECK_POINTS.Add(new RoomCheckPointState(section.MandatoryCheckPoints[i]));
            }
        }
    }

    internal sealed class PoliceTeamCoordinator
    {
        public const float ROOM_CHECK_SIGHT_RANGE = 5.5f;
        private const float ENTRANCE_CHECK_SIGHT_RANGE = 3.2f;

        private readonly Dictionary<int, RoomSearchRecord> ROOMS = new();
        private readonly List<RoomSearchRecord> ROOM_LIST = new();

        public IReadOnlyList<RoomSearchRecord> Rooms => ROOM_LIST;

        public PoliceTeamCoordinator(HeistMapTopology topology, PoliceDispatchSystem dispatch)
        {
            for (int i = 0; i < topology.Sections.Count; i++)
            {
                HeistSectionInfo sec = topology.Sections[i];
                if (!sec.IsCorridor && sec.MandatoryCheckPoints.Count > 0)
                {
                    RoomSearchRecord record = new(sec);
                    ROOMS[sec.Id] = record;
                    ROOM_LIST.Add(record);
                }
            }
            dispatch.PoliceRadioBroadcast += OnPoliceRadioAlertActioned;
        }

        public RoomSearchRecord GetRoom(int sectionId)
        {
            return ROOMS.TryGetValue(sectionId, out RoomSearchRecord rec) ? rec : null;
        }

        public bool UpdateVisualCheckPoints(int officerId, ChaseAIPerception perception, int officerSectionId, float now)
        {
            bool anyNewlyCleared = false;
            for (int r = 0; r < ROOM_LIST.Count; r++)
            {
                RoomSearchRecord room = ROOM_LIST[r];
                bool insideRoom = officerSectionId == room.SectionId;
                for (int i = 0; i < room.CheckPoints.Count; i++)
                {
                    RoomCheckPointState cp = room.CheckPoints[i];
                    if (cp.IsCleared || cp.Definition.RequiresInteraction)
                    {
                        continue;
                    }
                    bool isEntrance = cp.Definition.Kind == ROOM_CHECKPOINT_KIND.ENTRANCE;
                    if (!isEntrance && !insideRoom)
                    {
                        continue;
                    }
                    float maxDist = isEntrance && !insideRoom ? ENTRANCE_CHECK_SIGHT_RANGE : ROOM_CHECK_SIGHT_RANGE;
                    if (perception.CanSeePoint(cp.Definition.Position + Vector3.up * 0.35f, maxDist))
                    {
                        cp.IsCleared = true;
                        cp.IsBlocked = false;
                        cp.LastCheckedTime = now;
                        cp.CheckedByOfficerId = officerId;
                        anyNewlyCleared = true;
                    }
                }
            }
            return anyNewlyCleared;
        }

        public void ReserveRoom(int sectionId, int officerId)
        {
            if (!ROOMS.TryGetValue(sectionId, out RoomSearchRecord room))
            {
                return;
            }
            room.AssignedOfficerId = officerId;
            if (room.Status == ROOM_SEARCH_STATUS.UNSEARCHED || room.Status == ROOM_SEARCH_STATUS.DEFERRED)
            {
                room.Status = ROOM_SEARCH_STATUS.IN_PROGRESS;
            }
            for (int i = 0; i < room.CheckPoints.Count; i++)
            {
                room.CheckPoints[i].IsBlocked = false;
            }
        }

        public void ReleaseOfficerReservation(int officerId)
        {
            for (int i = 0; i < ROOM_LIST.Count; i++)
            {
                if (ROOM_LIST[i].AssignedOfficerId == officerId)
                {
                    ROOM_LIST[i].AssignedOfficerId = -1;
                }
            }
        }

        public void ReopenRoomForRecheck(int sectionId)
        {
            if (!ROOMS.TryGetValue(sectionId, out RoomSearchRecord room))
            {
                return;
            }
            for (int i = 0; i < room.CheckPoints.Count; i++)
            {
                room.CheckPoints[i].IsCleared = false;
                room.CheckPoints[i].IsBlocked = false;
            }
            room.Status = ROOM_SEARCH_STATUS.IN_PROGRESS;
        }

        public void FinalizeRoomAttempt(int sectionId, int officerId, float now)
        {
            if (!ROOMS.TryGetValue(sectionId, out RoomSearchRecord room))
            {
                return;
            }
            if (room.AssignedOfficerId == officerId)
            {
                room.AssignedOfficerId = -1;
            }
            if (room.UncheckedPoints == 0)
            {
                room.Status = ROOM_SEARCH_STATUS.CLEARED;
                room.LastClearedTime = now;
            }
            else
            {
                room.Status = ROOM_SEARCH_STATUS.DEFERRED;
                room.DeferredRetryAfter = now + 7.5f;
            }
        }

        private void OnPoliceRadioAlertActioned(RadioAlertMessage msg)
        {
            if (!ROOMS.TryGetValue(msg.SectionId, out RoomSearchRecord room) || msg.OccurredTime <= room.LastClueTime)
            {
                return;
            }
            room.LastClueTime = msg.OccurredTime;
            if (room.Status == ROOM_SEARCH_STATUS.CLEARED && msg.OccurredTime > room.LastClearedTime)
            {
                for (int i = 0; i < room.CheckPoints.Count; i++)
                {
                    if (room.CheckPoints[i].Definition.Kind != ROOM_CHECKPOINT_KIND.ENTRANCE)
                    {
                        room.CheckPoints[i].IsCleared = false;
                        room.CheckPoints[i].IsBlocked = false;
                    }
                }
                room.Status = ROOM_SEARCH_STATUS.IN_PROGRESS;
            }
        }

        public string BuildCompactSummary()
        {
            int cleared = 0;
            int deferred = 0;
            for (int i = 0; i < ROOM_LIST.Count; i++)
            {
                if (ROOM_LIST[i].Status == ROOM_SEARCH_STATUS.CLEARED)
                {
                    cleared++;
                }
                else if (ROOM_LIST[i].Status == ROOM_SEARCH_STATUS.DEFERRED)
                {
                    deferred++;
                }
            }
            if (ROOM_LIST.Count > 4)
            {
                return $"Rooms Cleared: {cleared}/{ROOM_LIST.Count} (Deferred: {deferred})";
            }
            StringBuilder sb = new(96);
            for (int i = 0; i < ROOM_LIST.Count; i++)
            {
                RoomSearchRecord r = ROOM_LIST[i];
                if (i > 0)
                {
                    sb.Append(" | ");
                }
                string tag = r.Status == ROOM_SEARCH_STATUS.CLEARED ? "CLR" : r.Status == ROOM_SEARCH_STATUS.DEFERRED ? "DEF" : $"{r.UncheckedPoints}left";
                sb.Append(r.RoomName).Append(':').Append(tag);
            }
            return sb.ToString();
        }
    }
}
