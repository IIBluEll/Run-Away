using System;
using UnityEngine;

namespace RunAway.Prototype
{
    internal sealed class HeistRunProgress
    {
        public const int GOAL = 800;
        public const int MAX_ATTEMPTS = 3;
        private const string SAVE_KEY = "RunAway.FirstPayment.v1";

        [Serializable]
        private sealed class RunData
        {
            public int Seed;
            public int Cash;
            public int Remaining = MAX_ATTEMPTS;
            public bool InMission;
            public bool Paid;
        }

        private RunData _data;

        public int Cash => _data.Cash;
        public int Remaining => _data.Remaining;
        public bool Paid => _data.Paid;
        public bool Ended => Paid || (Remaining == 0 && !_data.InMission);
        public bool Interrupted { get; private set; }

        public HeistRunProgress(int initialSeed)
        {
            string savedRun = PlayerPrefs.GetString(SAVE_KEY);
            _data = string.IsNullOrEmpty(savedRun) ? null : JsonUtility.FromJson<RunData>(savedRun);
            _data ??= new RunData { Seed = initialSeed };
            if (_data.InMission)
            {
                Interrupted = true;
                Settle(0);
            }
        }

        public bool Begin(int homeIndex, out int missionSeed)
        {
            missionSeed = unchecked(_data.Seed + (MAX_ATTEMPTS - Remaining) * 137 + homeIndex * 971);
            if (Ended || _data.InMission)
            {
                return false;
            }
            _data.Remaining--;
            _data.InMission = true;
            Interrupted = false;
            Save();
            return true;
        }

        public void CancelStart()
        {
            if (!_data.InMission)
            {
                return;
            }
            _data.Remaining++;
            _data.InMission = false;
            Save();
        }

        public void Settle(int recovered)
        {
            if (!_data.InMission)
            {
                return;
            }
            _data.InMission = false;
            _data.Cash += recovered;
            if (_data.Cash >= GOAL)
            {
                _data.Cash -= GOAL;
                _data.Paid = true;
            }
            Save();
        }

        public void NewRun()
        {
            _data = new RunData { Seed = unchecked(_data.Seed + 1543) };
            Interrupted = false;
            Save();
        }

        private void Save()
        {
            PlayerPrefs.SetString(SAVE_KEY, JsonUtility.ToJson(_data));
            PlayerPrefs.Save();
        }
    }
}
