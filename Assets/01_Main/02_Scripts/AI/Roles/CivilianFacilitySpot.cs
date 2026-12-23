using UnityEngine;

namespace RunAway.AI
{
    internal enum FACILITY_ACTIVITY_KIND
    {
        WATCH_TV,
        SLEEP,
        DRINK_WATER,
        MEAL_OR_TIDY
    }

    internal sealed class CivilianFacilitySpot
    {
        public int FacilityId { get; }
        public int SectionId { get; }
        public string Label { get; }
        public FACILITY_ACTIVITY_KIND ActivityKind { get; }
        public Vector3 StandPosition { get; }
        public Vector3 LookDirection { get; }
        public float BasePreference { get; }

        public CivilianFacilitySpot(int facilityId, int sectionId, string label, FACILITY_ACTIVITY_KIND activityKind, Vector3 standPosition, Vector3 lookDirection, float basePreference)
        {
            FacilityId = facilityId;
            SectionId = sectionId;
            Label = label;
            ActivityKind = activityKind;
            StandPosition = standPosition;
            LookDirection = lookDirection.sqrMagnitude > 0.001f ? lookDirection.normalized : Vector3.forward;
            BasePreference = Mathf.Clamp01(basePreference);
        }
    }
}
