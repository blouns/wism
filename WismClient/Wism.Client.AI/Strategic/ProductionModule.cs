using System.Collections.Generic;
using System.Linq;
using Wism.Client.AI.Framework;
using Wism.Client.AI.Services;
using Wism.Client.Commands;
using Wism.Client.Commands.Cities;
using Wism.Client.Commands.Players;
using Wism.Client.Common;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.Core.Armies;
using Wism.Client.Core.Armies.DeploymentStrategies;
using Wism.Client.MapObjects;
using Wism.Client.Modules;
using Wism.Client.Modules.Infos;

namespace Wism.Client.AI.Strategic
{
    public class ProductionModule : ITurnModule
    {
        private const int MinimumDestinationDistanceGain = 3;
        private const int MaximumVectorDestinationLoad = 3;
        private const int CandidateVectorDestinationLoad = 5;
        private const int LongRangePressureDistance = 8;

        private readonly CityController cityController;
        private readonly CityTargetEvaluator cityTargetEvaluator;
        private readonly GarrisonPolicy garrisonPolicy;
        private readonly IWismLogger logger;
        private readonly bool useExpandedProductionRouting;
        public double UnsupportedBuildRiskWeight { get; set; } = 8.0;
        private readonly HashSet<string> handledTurns = new HashSet<string>();

        public ProductionModule(CityController cityController, IWismLogger logger)
            : this(cityController, logger, false)
        {
        }

        public ProductionModule(CityController cityController, IWismLogger logger, bool useExpandedProductionRouting)
            : this(cityController, new CityTargetEvaluator(), logger, useExpandedProductionRouting)
        {
        }

        public ProductionModule(CityController cityController, CityTargetEvaluator cityTargetEvaluator, IWismLogger logger)
            : this(cityController, cityTargetEvaluator, logger, false)
        {
        }

        public ProductionModule(CityController cityController, CityTargetEvaluator cityTargetEvaluator, IWismLogger logger, bool useExpandedProductionRouting)
            : this(cityController, cityTargetEvaluator, logger, useExpandedProductionRouting, new GarrisonPolicy())
        {
        }

        public ProductionModule(CityController cityController, CityTargetEvaluator cityTargetEvaluator, IWismLogger logger,
            bool useExpandedProductionRouting, GarrisonPolicy garrisonPolicy)
        {
            this.garrisonPolicy = garrisonPolicy ?? new GarrisonPolicy();
            this.cityController = cityController;
            this.cityTargetEvaluator = cityTargetEvaluator;
            this.logger = logger;
            this.useExpandedProductionRouting = useExpandedProductionRouting;
        }

        public IEnumerable<ICommandAction> GenerateCommands(World world)
        {
            var commands = new List<ICommandAction>();
            var player = Game.Current.GetCurrentPlayer();
            if (player == null || player.IsHuman || player.IsDead)
            {
                return commands;
            }

            var turnKey = string.Format("{0}:{1}", player.Clan.ShortName, player.Turn);
            if (handledTurns.Contains(turnKey))
            {
                return commands;
            }

            handledTurns.Add(turnKey);

            var review = new ReviewProductionCommand(cityController, player);
            commands.Add(review);
            commands.Add(new RenewProductionCommand(cityController, player, review));

            var ownedCities = player.GetCities()
                .Where(c => c != null)
                .ToList();
            var pressureTargets = world.GetCities()
                .Where(c => c != null && c.Clan != player.Clan)
                .ToList();

            foreach (var city in ownedCities)
            {
                var emergency = ChooseEarlierLocalDefender(city, ownedCities, player);
                if (emergency != null)
                {
                    // StartProduction validates before replacing an existing project.
                    // Do not stop first: a failed replacement must preserve that project.
                    commands.Add(new StartProductionCommand(cityController, city,
                        ModFactory.FindArmyInfo(emergency.ArmyInfoName)));
                    continue;
                }

                if (city.Barracks.ProducingArmy())
                {
                    continue;
                }
                var pressureTarget = SelectPressureTarget(city, pressureTargets);
                var relief = ChooseWatchRelief(city, player);
                var destination = relief == null ? ChooseDestination(city, ownedCities, pressureTargets, pressureTarget) : null;
                var production = relief ?? ChooseRoutineGarrisonProduction(city, player) ??
                    ChooseProduction(city, pressureTarget, destination);
                if (production == null)
                {
                    continue;
                }

                var armyInfo = ModFactory.FindArmyInfo(production.ArmyInfoName);
                if (armyInfo == null)
                {
                    continue;
                }

                // Do not send a land reinforcement away from an accessible
                // local front for a marginal gain after three turns in transit.
                if (destination != null && pressureTarget != null &&
                    Game.Current.Players.Count(p => !p.IsDead) > 2 &&
                    IsLandDefender(armyInfo) && destination.MusterArmies().Count > 0 &&
                    this.cityTargetEvaluator.GetDistanceToCity(city.Tile, pressureTarget) <= production.Moves &&
                    HasLocalApproach(city, armyInfo, pressureTarget))
                    destination = null;

                commands.Add(new StartProductionCommand(cityController, city, armyInfo, destination));

                var destinationText = destination == null ? city.ShortName : destination.ShortName;
                if (Log.InformationEnabled)
                    logger.LogInformation(string.Format("[Production] {0} starting {1} in {2} for {3}.", player.Clan.ShortName, armyInfo.ShortName, city.ShortName, destinationText));
            }

            return commands;
        }

        private ProductionInfo ChooseEarlierLocalDefender(City city, List<City> ownedCities, Player player)
        {
            // Reconsider a stranded capital replacement, not normal frontier
            // production choices, forward delivery plans, or the opening build order.
            var project = city.Barracks.ArmyInTraining;
            if (city != player.Capitol || project == null ||
                (project.DestinationCity != null && project.DestinationCity != city))
            {
                return null;
            }
            if (city.GetTiles().SelectMany(tile => tile.GetAllArmies())
                .Any(army => army.Player == player && !army.IsDead))
            {
                return null;
            }

            var quickest = city.Barracks.GetProductionKinds()
                .Where(info => info.TurnsToProduce > 0 && info.Strength > 0)
                .Where(info => IsLandDefender(ModFactory.FindArmyInfo(info.ArmyInfoName)) &&
                    city.Barracks.CanStartProduction(ModFactory.FindArmyInfo(info.ArmyInfoName)))
                .OrderBy(info => info.TurnsToProduce)
                .ThenByDescending(info => info.Strength)
                .ThenBy(info => info.Upkeep)
                .ThenBy(info => info.ArmyInfoName)
                .FirstOrDefault();
            if (quickest == null || EarliestLocalReplacement(city, ownedCities) <= quickest.TurnsToProduce)
            {
                return null;
            }

            return this.garrisonPolicy.CanEnemyReachCity(city, player, 2) ? quickest : null;
        }

        internal static bool IsLandDefender(ArmyInfo info)
        {
            return info != null && (info.CanWalk || info.CanFly);
        }

        // A nearby objective across a channel is not a local front. Only
        // override transport when a direct approach exists. Actual movement
        // still uses normal pathfinding, terrain costs and attack checks.
        private static bool HasLocalApproach(City origin, ArmyInfo type, City target)
        {
            if (!new DefaultDeploymentStrategy().TryFindNextOpenTile(origin.Player, type, origin.Tile, out var at) ||
                at.City != origin)
                return false;
            var end = target.Tile;
            var map = World.Current.Map;
            while (at != end)
            {
                var next = map[at.X + System.Math.Sign(end.X - at.X), at.Y + System.Math.Sign(end.Y - at.Y)];
                if (next == null) return false;
                if (next.City == target) return true;
                if (!next.CanTraverseHere(origin.Clan, type)) return false;
                at = next;
            }
            return false;
        }

        private bool NeedsRoutineDefender(City city, Player player)
        {
            var target = this.garrisonPolicy.GetRoutineDefenderTarget(city, player);
            return target > 0 && city.GetTiles().SelectMany(tile => tile.GetAllArmies())
                .Distinct().Count(army => !army.IsDead && army.Player == player &&
                    !(army is Hero) && !army.IsSpecial() && (army.CanWalk || army.CanFly)) < target;
        }

        private ProductionInfo ChooseWatchRelief(City city, Player player)
        {
            // Do not displace a first opening order or an active project.
            if (player.Turn <= 1 || !GarrisonPolicy.IsHomeCity(city, player)) return null;
            var residents = city.GetTiles().SelectMany(tile => tile.GetAllArmies())
                .Where(a => !a.IsDead && a.Player == player).Distinct().ToList();
            var hero = residents.OfType<Hero>().FirstOrDefault();
            if (hero == null || residents.Count > 2 ||
                (residents.Count == 2 && !residents.Any(a => !(a is Hero) && a.Moves > hero.Moves)) ||
                !this.garrisonPolicy.CanEnemyReachCity(city, player, 2)) return null;
            return QuickLocalGuard(city);
        }

        internal static ProductionInfo QuickLocalGuard(City city)
        {
            return city.Barracks.GetProductionKinds()
                .Where(info => info.TurnsToProduce == 1 && info.Strength > 0)
                .Where(info =>
                {
                    var kind = ModFactory.FindArmyInfo(info.ArmyInfoName);
                    return IsLandDefender(kind) && !kind.IsSpecial && city.Barracks.CanStartProduction(kind);
                })
                .OrderByDescending(info => info.Strength).ThenBy(info => info.Upkeep)
                .ThenBy(info => info.ArmyInfoName).FirstOrDefault();
        }

        private ProductionInfo ChooseRoutineGarrisonProduction(City city, Player player)
        {
            if (!this.NeedsRoutineDefender(city, player)) return null;
            // Only idle projects reach this branch. Do not cancel paid production
            // or count a unit still in transit as an arrived garrison.
            return city.Barracks.GetProductionKinds()
                .Where(info => info.TurnsToProduce > 0 && info.Strength > 0)
                .Where(info =>
                {
                    var kind = ModFactory.FindArmyInfo(info.ArmyInfoName);
                    return IsLandDefender(kind) && !kind.IsSpecial && city.Barracks.CanStartProduction(kind);
                })
                .OrderBy(info => info.TurnsToProduce)
                .ThenByDescending(info => info.Strength)
                .ThenBy(info => info.Upkeep)
                .ThenBy(info => info.ArmyInfoName)
                .FirstOrDefault();
        }

        private static int EarliestLocalReplacement(City target, List<City> ownedCities)
        {
            var earliest = int.MaxValue;
            var deployment = new DefaultDeploymentStrategy();
            foreach (var source in ownedCities)
            {
                // Deliveries are FIFO, at most one per source per turn. Preserve
                // paid units already in transit and account for those ahead of them.
                var previousDelivery = 0;
                var blockedQueue = false;
                foreach (var delivery in source.Barracks.ArmiesToDeliver ?? new Queue<ArmyInTraining>())
                {
                    if (!deployment.TryFindNextOpenTile(source.Player, delivery.ArmyInfo,
                        (delivery.DestinationCity ?? source).Tile, out _))
                    {
                        // A blocked head does not advance; later deliveries have
                        // no established arrival time until that blockage clears.
                        blockedQueue = true;
                        break;
                    }
                    previousDelivery = System.Math.Max(previousDelivery + 1, delivery.TurnsToDeliver);
                    if ((delivery.DestinationCity ?? source) == target && IsLandDefender(delivery.ArmyInfo))
                    {
                        earliest = System.Math.Min(earliest, previousDelivery);
                    }
                }

                var training = source.Barracks.ArmyInTraining;
                if (training == null || (training.DestinationCity ?? source) != target || !IsLandDefender(training.ArmyInfo))
                {
                    continue;
                }

                if (!deployment.TryFindNextOpenTile(source.Player, training.ArmyInfo, target.Tile, out _) ||
                    (training.DestinationCity != null && blockedQueue))
                {
                    continue;
                }
                var arrival = System.Math.Max(0, training.TurnsToProduce);
                if (training.DestinationCity != null)
                {
                    // Production precedes delivery processing at turn start.
                    arrival += System.Math.Max(0, training.TurnsToDeliver - 1);
                    arrival = System.Math.Max(arrival, previousDelivery + 1);
                }
                earliest = System.Math.Min(earliest, arrival);
            }
            return earliest;
        }

        private City ChooseDestination(
            City productionCity,
            List<City> ownedCities,
            List<City> pressureTargets,
            City pressureTarget = null)
        {
            if (this.NeedsRoutineDefender(productionCity, productionCity?.Player))
                return null;
            if (productionCity == null || ownedCities == null || ownedCities.Count < 2 || pressureTargets == null || pressureTargets.Count == 0)
            {
                return null;
            }

            var target = pressureTarget ?? SelectPressureTarget(productionCity, pressureTargets);
            if (target == null)
            {
                return null;
            }

            var productionDistance = this.cityTargetEvaluator.GetDistanceToCity(productionCity.Tile, target);
            var maximumDestinationLoad = this.useExpandedProductionRouting
                ? CandidateVectorDestinationLoad
                : MaximumVectorDestinationLoad;
            var destination = ownedCities
                .Where(city => city != null && city != productionCity)
                .Select(city => new
                {
                    City = city,
                    DistanceToTarget = this.cityTargetEvaluator.GetDistanceToCity(city.Tile, target),
                    DistanceFromProduction = this.cityTargetEvaluator.GetDistanceToCity(productionCity.Tile, city)
                })
                .Where(candidate => candidate.DistanceToTarget < productionDistance)
                .Where(candidate => GetDestinationLoad(candidate.City, ownedCities) < maximumDestinationLoad)
                .OrderBy(candidate => candidate.DistanceToTarget)
                .ThenBy(candidate => candidate.DistanceFromProduction)
                .ThenBy(candidate => candidate.City.ShortName)
                .FirstOrDefault();

            if (destination == null)
            {
                return null;
            }

            return productionDistance - destination.DistanceToTarget >= MinimumDestinationDistanceGain
                ? destination.City
                : null;
        }

        private static int GetDestinationLoad(City destination, List<City> ownedCities)
        {
            var garrison = destination.MusterArmies()
                .Count(army => army.Clan == destination.Clan);
            var incoming = ownedCities
                .Where(city => city?.Barracks != null)
                .SelectMany(city => city.Barracks.ArmiesToDeliver == null
                    ? Enumerable.Empty<ArmyInTraining>()
                    : city.Barracks.ArmiesToDeliver)
                .Count(army => army.DestinationCity == destination);
            var trainingForDestination = ownedCities
                .Where(city => city?.Barracks?.ArmyInTraining?.DestinationCity == destination)
                .Count();

            return garrison + incoming + trainingForDestination;
        }

        private City SelectPressureTarget(City productionCity, List<City> pressureTargets)
        {
            var strategicTarget = SelectStrategicPressureTarget(productionCity, pressureTargets);
            if (strategicTarget != null)
            {
                return strategicTarget;
            }

            return pressureTargets
                .Where(city => city?.Tile != null)
                .Select(city => new
                {
                    City = city,
                    Score = ScorePressureTarget(productionCity, city),
                    Distance = this.cityTargetEvaluator.GetDistanceToCity(productionCity.Tile, city)
                })
                .OrderByDescending(candidate => candidate.Score)
                .ThenBy(candidate => candidate.Distance)
                .ThenBy(candidate => candidate.City.ShortName)
                .Select(candidate => candidate.City)
                .FirstOrDefault();
        }

        private City SelectStrategicPressureTarget(City productionCity, List<City> pressureTargets)
        {
            var player = Game.Current.GetCurrentPlayer();
            var plan = ClassicStrategicPlanner.GetPlan(player?.Clan?.ShortName);
            if (plan?.Objectives == null)
            {
                return null;
            }

            var strategicTargetNames = plan.Objectives
                .Where(objective => objective != null && objective.Status == "Active")
                .Where(objective => objective.Kind == "Expand" || objective.Kind == "Siege")
                .Where(objective => !string.IsNullOrWhiteSpace(objective.TargetCityShortName))
                .OrderByDescending(objective => objective.Priority)
                .ThenBy(objective => objective.TargetCityShortName)
                .Select(objective => objective.TargetCityShortName)
                .ToList();

            return pressureTargets
                .Where(city => city?.Tile != null)
                .Where(city => strategicTargetNames.Contains(city.ShortName))
                .OrderBy(city => strategicTargetNames.IndexOf(city.ShortName))
                .ThenBy(city => this.cityTargetEvaluator.GetDistanceToCity(productionCity.Tile, city))
                .ThenBy(city => city.ShortName)
                .FirstOrDefault();
        }

        private double ScorePressureTarget(City productionCity, City target)
        {
            var distance = this.cityTargetEvaluator.GetDistanceToCity(productionCity.Tile, target);
            var value = 1.0 + (target.Income / 20.0) + (target.Defense / 20.0);
            var owner = target.Clan?.Player;

            if (target.Clan == null || target.Clan.ShortName == "Neutral")
            {
                value += 1.25;
            }
            else
            {
                value += 2.0;
            }

            if (owner != null)
            {
                if (owner.CityCount == 1)
                {
                    value += 12.0;
                }

                if (owner.Capitol == target)
                {
                    value += 1.5;
                }
            }

            if (!target.MusterArmies().Any(army => army.Clan != productionCity.Clan))
            {
                value += 2.0;
            }

            return value / (distance + 1);
        }

        private ProductionInfo ChooseProduction(City city, City pressureTarget, City destination)
        {
            var useMobilityDoctrine = ShouldUseMobilityDoctrine(city, pressureTarget, destination);
            var defenders = pressureTarget?.MusterArmies()
                .Where(army => army.Clan != city.Clan).ToList();
            var defendedStrength = defenders != null && defenders.Count > 0
                ? defenders.Average(army => army.Strength) + defenders.Sum(army => army.GetDefenseModifier()) +
                    (pressureTarget.Clan?.ShortName == "Neutral" ? 0 : pressureTarget.Defense)
                : 0;
            return city.Barracks.GetProductionKinds()
                .OrderByDescending(info => (defendedStrength > 0 && !useMobilityDoctrine
                    ? AssaultProductionScore(info, (int)System.Math.Ceiling(defendedStrength))
                    : ProductionScore(info, useMobilityDoctrine)) -
                    UnsupportedBuildRiskWeight * UnsupportedBuildDelay(city, info))
                .ThenBy(info => info.TurnsToProduce)
                .ThenBy(info => info.Upkeep)
                .ThenBy(info => info.ArmyInfoName)
                .FirstOrDefault();
        }

        private static double AssaultProductionScore(ProductionInfo info, int defenseStrength)
        {
            var win = CombatEstimator.EstimateDuelWinProbability(info.Strength, defenseStrength);
            var turns = System.Math.Max(1, info.TurnsToProduce);
            // Expected defender losses per replacement turn rewards useful siege reinforcements.
            return 100.0 * win / System.Math.Max(0.01, 1.0 - win) / turns;
        }

        public static int UnsupportedBuildDelay(City city, ProductionInfo production)
        {
            var player = city?.Clan?.Player;
            if (player == null || player.GetArmies().Any(army => !army.IsDead && !(army is Hero))) return 0;
            var quickest = city.Barracks.GetProductionKinds()
                .Where(info => { var kind = ModFactory.FindArmyInfo(info.ArmyInfoName); return kind != null && (kind.CanWalk || kind.CanFly); })
                .Select(info => System.Math.Max(1, info.TurnsToProduce)).DefaultIfEmpty(1).Min();
            // Exposure is avoidable delay without a standing field army, not city occupancy.
            return System.Math.Max(0, production.TurnsToProduce - quickest);
        }

        private bool ShouldUseMobilityDoctrine(City city, City pressureTarget, City destination)
        {
            if (destination != null && destination != city)
            {
                return true;
            }

            if (city?.Tile == null || pressureTarget == null)
            {
                return false;
            }

            return this.cityTargetEvaluator.GetDistanceToCity(city.Tile, pressureTarget) >= LongRangePressureDistance;
        }

        private static double ProductionScore(ProductionInfo info, bool useMobilityDoctrine)
        {
            return useMobilityDoctrine
                ? MobilityProductionScore(info)
                : EfficientProductionScore(info);
        }

        private static double EfficientProductionScore(ProductionInfo info)
        {
            var turns = info.TurnsToProduce <= 0 ? 1 : info.TurnsToProduce;
            var upkeep = info.Upkeep <= 0 ? 1 : info.Upkeep;
            return ((info.Strength * 3.0) + info.Moves) / (turns + (upkeep / 10.0));
        }

        private static double MobilityProductionScore(ProductionInfo info)
        {
            var turns = info.TurnsToProduce <= 0 ? 1 : info.TurnsToProduce;
            var upkeep = info.Upkeep <= 0 ? 1 : info.Upkeep;
            var armyInfo = ModFactory.FindArmyInfo(info.ArmyInfoName);
            var mobility = info.Moves;
            var strength = info.Strength;
            var score = (strength * 2.0) + (mobility * 3.0) - (turns * 2.0) - (upkeep / 4.0);

            if (armyInfo != null && !armyInfo.CanWalk && !armyInfo.CanFly)
            {
                score -= 20.0;
            }

            return score;
        }
    }
}
