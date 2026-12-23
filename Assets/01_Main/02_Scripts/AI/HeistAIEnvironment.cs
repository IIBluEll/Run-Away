using System.Collections.Generic;
using UnityEngine;

namespace RunAway.AI
{
    internal sealed class HeistAIEnvironment
    {
        public HeistMapTopology Topology { get; }
        public LayerMask ObstacleMask { get; }
        public Vector3 CorridorHubPosition { get; }
        public IReadOnlyList<EvidenceObject> EvidenceObjects { get; }
        public IReadOnlyList<CivilianFacilitySpot> Facilities { get; }
        public IReadOnlyList<AIHidingSpot> HidingSpots { get; }
        public IReadOnlyList<Vector3> SafeRetreatAnchors { get; }

        public HeistAIEnvironment(HeistMapTopology topology, LayerMask obstacleMask, Vector3 corridorHubPosition, IReadOnlyList<EvidenceObject> evidenceObjects, IReadOnlyList<CivilianFacilitySpot> facilities, IReadOnlyList<AIHidingSpot> hidingSpots, IReadOnlyList<Vector3> safeRetreatAnchors)
        {
            Topology = topology;
            ObstacleMask = obstacleMask;
            CorridorHubPosition = corridorHubPosition;
            EvidenceObjects = evidenceObjects;
            Facilities = facilities;
            HidingSpots = hidingSpots;
            SafeRetreatAnchors = safeRetreatAnchors;
        }
    }
}
