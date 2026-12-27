using System;
using System.Runtime.Serialization;
using Wism.Client.Core;

namespace Wism.Client.Data.Entities
{
    [DataContract]
    public class GameEntity
    {
        [DataMember] public DateTime Timestamp { get; set; }

        [DataMember] public RandomEntity Random { get; set; }

        [DataMember] public HeroRecruitmentEntity HeroRecruitment { get; set; }

        [DataMember] public int CurrentPlayerIndex { get; set; }

        [DataMember] public GameState GameState { get; set; }

        [DataMember] public VictoryOutcomeSnapshot VictoryOutcome { get; set; }

        [DataMember] public int[] SelectedArmyIds { get; set; }

        [DataMember] public PlayerEntity[] Players { get; set; }

        [DataMember] public WorldEntity World { get; set; }

        [DataMember] public AssemblyEntity WarStrategy { get; set; }

        [DataMember] public AssemblyEntity[] TraversalStrategies { get; set; }

        [DataMember] public AssemblyEntity[] MovementStrategies { get; set; }

        [DataMember] public AssemblyEntity PathingStrategy { get; set; }

        [DataMember] public int LastArmyId { get; set; }

        [DataMember] public ModKitSelectionEntity ModKitSelection { get; set; }

        [DataMember] public StrategicPlanEntity[] StrategicPlans { get; set; }
    }

    [DataContract]
    public sealed class HeroRecruitmentEntity
    {
        [DataMember] public int[] Order { get; set; }
        [DataMember] public int NextIndex { get; set; }

        internal HeroRecruitmentEntity Copy() => new HeroRecruitmentEntity
        {
            Order = (int[])Order.Clone(),
            NextIndex = NextIndex
        };
    }
}
