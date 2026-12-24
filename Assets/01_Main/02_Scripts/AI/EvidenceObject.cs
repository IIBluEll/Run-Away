using UnityEngine;

namespace RunAway.AI
{
    internal enum EVIDENCE_OBJECT_KIND
    {
        DRAWER,
        VALUABLE_DISPLAY
    }

    internal sealed class EvidenceObject
    {
        public int ObjectId { get; }
        public int SectionId { get; }
        public string Label { get; }
        public EVIDENCE_OBJECT_KIND Kind { get; }
        public Vector3 ObservePosition { get; }
        public Vector3 InspectStandPosition { get; }

        // Drawer state
        public bool BaselineOpen { get; }
        public bool CurrentOpen { get; private set; }
        public bool IsNormalResidentUse { get; private set; }
        public int OpenRevision { get; private set; }
        public int OpenIncidentId { get; private set; }

        // Valuable state
        public bool BaselineHasValuable { get; }
        public bool CurrentHasValuable { get; private set; }
        public bool ValuableInsideDrawer { get; }
        public int LootValue { get; }
        public int MissingRevision { get; private set; }
        public int MissingIncidentId { get; private set; }

        private readonly Transform _drawerLeafTrans;
        private readonly Vector3 _closedLocalPos;
        private readonly Vector3 _openLocalPos;
        private readonly GameObject _lootVisualObj;
        private bool _lootVisibleToPlayer = true;

        public bool HasOpenDrawerAnomaly =>
            Kind == EVIDENCE_OBJECT_KIND.DRAWER &&
            CurrentOpen != BaselineOpen &&
            !IsNormalResidentUse;

        public bool HasMissingValuable =>
            BaselineHasValuable && !CurrentHasValuable;

        public bool IsMissingValuableExternallyVisible =>
            HasMissingValuable && (!ValuableInsideDrawer || CurrentOpen);

        public bool CanPlayerTakeLoot =>
            CurrentHasValuable && (!ValuableInsideDrawer || CurrentOpen);

        public EvidenceObject(
            int objectId,
            int sectionId,
            string label,
            EVIDENCE_OBJECT_KIND kind,
            Vector3 observePosition,
            Vector3 inspectStandPosition,
            bool baselineOpen,
            bool hasValuable,
            int lootValue,
            GameObject lootVisualObj,
            Transform drawerLeafTrans = null,
            Vector3 closedLocalPos = default,
            Vector3 openLocalPos = default)
        {
            ObjectId = objectId;
            SectionId = sectionId;
            Label = label;
            Kind = kind;
            ObservePosition = observePosition;
            InspectStandPosition = inspectStandPosition;
            BaselineOpen = baselineOpen;
            CurrentOpen = baselineOpen;
            BaselineHasValuable = hasValuable;
            CurrentHasValuable = hasValuable;
            ValuableInsideDrawer = kind == EVIDENCE_OBJECT_KIND.DRAWER && hasValuable;
            LootValue = hasValuable ? lootValue : 0;
            _lootVisualObj = lootVisualObj;
            _drawerLeafTrans = drawerLeafTrans;
            _closedLocalPos = closedLocalPos;
            _openLocalPos = openLocalPos;
            RefreshVisuals();
        }

        public void SetDrawerOpen(bool open, bool byResident = false)
        {
            if (Kind != EVIDENCE_OBJECT_KIND.DRAWER || CurrentOpen == open)
            {
                return;
            }
            CurrentOpen = open;
            IsNormalResidentUse = byResident && open;
            if (open && !byResident && CurrentOpen != BaselineOpen)
            {
                OpenRevision++;
                OpenIncidentId = HeistIncidentIds.NextIncidentId();
            }
            RefreshVisuals();
        }

        public int TakeLoot()
        {
            if (!CanPlayerTakeLoot)
            {
                return 0;
            }
            CurrentHasValuable = false;
            MissingRevision++;
            MissingIncidentId = HeistIncidentIds.NextIncidentId();
            RefreshVisuals();
            return LootValue;
        }

        public void SetLootVisibility(bool visible)
        {
            if (_lootVisibleToPlayer == visible)
            {
                return;
            }
            _lootVisibleToPlayer = visible;
            RefreshVisuals();
        }

        private void RefreshVisuals()
        {
            if (_drawerLeafTrans != null)
            {
                _drawerLeafTrans.localPosition = CurrentOpen ? _openLocalPos : _closedLocalPos;
            }
            if (_lootVisualObj != null)
            {
                bool showLoot = _lootVisibleToPlayer && CurrentHasValuable && (!ValuableInsideDrawer || CurrentOpen);
                _lootVisualObj.SetActive(showLoot);
            }
        }
    }
}
