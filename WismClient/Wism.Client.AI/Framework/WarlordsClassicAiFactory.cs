using System;
using System.Collections.Generic;
using Wism.Client.AI.CommandProviders;
using Wism.Client.AI.InfluenceMaps;
using Wism.Client.AI.Services;
using Wism.Client.AI.Strategic;
using Wism.Client.AI.Tactical;
using Wism.Client.Common;
using Wism.Client.Controllers;
using Wism.Client.Pathing;

namespace Wism.Client.AI.Framework
{
    public static class WarlordsClassicAiFactory
    {
        private static readonly Dictionary<string, (string Name, bool ClassicStrategy, bool InfluenceMap,
            bool CandidateProduction, double UnsupportedBuildRiskWeight)> NamedProfiles =
            new Dictionary<string, (string, bool, bool, bool, double)>(StringComparer.OrdinalIgnoreCase)
            {
                { "tactical", ("tactical", false, true, false, 8.0) },
                { "strategic", ("strategic", true, false, true, 8.0) },
                { "strategic-baseline", ("strategic-baseline", true, false, false, 8.0) },
                { "strategic-no-im", ("strategic-no-im", true, false, false, 8.0) },
                { "strategic-candidate-production", ("strategic-candidate-production", true, false, true, 8.0) },
                { "strategic-production-risk-control", ("strategic-production-risk-control", true, false, true, 0.0) }
            };

        public static (string Name, bool ClassicStrategy, bool InfluenceMap, bool CandidateProduction,
            double UnsupportedBuildRiskWeight) ResolveNamedProfile(string aiProfile)
        {
            if (aiProfile != null && NamedProfiles.TryGetValue(aiProfile, out var profile))
                return profile;

            throw new ArgumentException("Unknown AI profile. Use a named profile without a difficulty suffix: " +
                string.Join(", ", NamedProfiles.Keys) + ".", nameof(aiProfile));
        }

        public static AiController CreateController(
            ControllerProvider controllerProvider,
            IWismLogger logger,
            IPathingStrategy pathingStrategy = null,
            string aiProfile = "tactical",
            Action<string, TimeSpan> timingSink = null)
        {
            var baseProfile = AiDifficultyPolicy.GetBaseProfile(aiProfile);
            // Existing callers retain the legacy fallback; strict callers resolve the name first.
            if (baseProfile == null || !NamedProfiles.TryGetValue(baseProfile, out var profile))
                profile = (baseProfile, true, true, false, 8.0);
            pathingStrategy = pathingStrategy ?? new AStarPathingStrategy();
            var pathfinder = new PathfindingService(pathingStrategy);
            var garrisonPolicy = new GarrisonPolicy();
            var allowTempleSearch = !profile.ClassicStrategy;

            // Single shared spatial advisor: the controller floods it once per turn and exposes
            // the cached instance for strategic/tactical consumers (Workstream A2).
            var spatialAdvisor = profile.InfluenceMap
                ? (ISpatialAdvisor)new ForwardFeedInfluenceMap()
                : new NoOpSpatialAdvisor();

            return new AiController(
                profile.ClassicStrategy
                    ? (IStrategicModule)new ClassicStrategicModule(new ClassicStrategicPlanner(spatialAdvisor, pathingStrategy))
                    : new SimpleStrategicModule(),
                new List<ITacticalModule>
                {
                    new CityDefenseModule(controllerProvider.ArmyController, logger),
                    new CaptureModule(controllerProvider.ArmyController, controllerProvider.CityController, garrisonPolicy, logger),
                    new ExterminationModule(pathfinder, pathingStrategy, controllerProvider.ArmyController, new CombatEstimator(), garrisonPolicy, logger, spatialAdvisor),
                    new SearchModule(controllerProvider.ArmyController, controllerProvider.HeroController, controllerProvider.LocationController, pathingStrategy, garrisonPolicy, logger, allowTempleSearch),
                    new RallyModule(controllerProvider.ArmyController, pathingStrategy, garrisonPolicy, logger)
                },
                new List<ITurnModule>
                {
                    new ProductionModule(controllerProvider.CityController, new CityTargetEvaluator(), logger, profile.CandidateProduction, garrisonPolicy)
                    { UnsupportedBuildRiskWeight = profile.UnsupportedBuildRiskWeight }
                },
                logger,
                spatialAdvisor,
                timingSink,
                garrisonPolicy) { IslandAssault = new IslandAssault(controllerProvider) };
        }

        public static AdaptaCommandProvider CreateCommandProvider(
            ControllerProvider controllerProvider,
            IWismLogger logger,
            IPathingStrategy pathingStrategy = null,
            string aiProfile = "tactical",
            Action<string, TimeSpan> timingSink = null)
        {
            return new AdaptaCommandProvider(
                logger,
                CreateController(controllerProvider, logger, pathingStrategy, aiProfile, timingSink),
                controllerProvider);
        }

    }
}
