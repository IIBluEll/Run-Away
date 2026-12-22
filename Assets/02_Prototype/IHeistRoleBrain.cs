using HideSeek.AI;

namespace RunAway.Prototype
{
    internal interface IHeistRoleBrain
    {
        int ActorId { get; }
        HEIST_ROLE Role { get; }
        string StateLabel { get; }
        string SubStatusLabel { get; }
        string AlertStageLabel { get; }
        float SuspicionValue { get; }
        HeistSearch ActiveSearch { get; }
        HeistClue LatestClue { get; }
        UtilityDecisionGovernor DecisionGovernor { get; }
        SEARCH_END_REASON LastSearchEndReason { get; }
        string ExtraDebugLine { get; }

        void Tick(ChaseAIVisualObservation observation, float deltaTime);
        void OnNoiseHeard(ChaseAIAudioObservation audio);
        void OnWitnessedTargetHide(AIHidingSpot hidingSpot);
        void Dispose();
    }
}
