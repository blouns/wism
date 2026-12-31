using System.Collections.Generic;
using System;
using Wism.Client.AI.Tactical;
using Wism.Client.Commands.Armies;
using Wism.Client.Commands;
using Wism.Client.Commands.Cities;
using Wism.Client.Controllers;
using Wism.Client.Core;
using Wism.Client.MapObjects;
using System.Linq;
using Wism.Client.AI.Strategic;
using Wism.Client.Modules;
using Wism.Client.AI.Framework;
using Wism.Client.AI.Services;
using Wism.Client.Common;
using Wism.Client.Pathing;

public class CaptureModule : ITacticalModule, IBlockedReasonProvider
{
    private const double ImmediateCaptureUtility = 10.0;
    private const int MaxCandidateCitiesPerStack = 24;

    private readonly ArmyController armyController;
    private readonly CityController cityController;
    private readonly GarrisonPolicy garrisonPolicy;
    private readonly CityTargetEvaluator cityTargetEvaluator;
    private readonly CombatEstimator combatEstimator;
    private readonly IWismLogger logger;
    private readonly bool shouldLog;
    private readonly Dictionary<string, string> bidTargetByArmyKey = new Dictionary<string, string>();
    private readonly Dictionary<string, City> bidTargetCityByArmyKey = new Dictionary<string, City>();
    private readonly Dictionary<int, City> bidTargetCityByLeadArmyId = new Dictionary<int, City>();

    private CaptureDecisionPaths decisionPaths;

    internal IDisposable BeginDecisionPaths()
    {
        if (this.decisionPaths != null)
            throw new InvalidOperationException("A capture planning scope is already active.");
        var strategy = Game.Current.PathingStrategy;
        // Do not memoize custom strategies with unknown determinism or side effects.
        if (strategy == null || (strategy.GetType() != typeof(DijkstraPathingStrategy) &&
            strategy.GetType() != typeof(AStarPathingStrategy))) return null;
        this.decisionPaths = new CaptureDecisionPaths(strategy, () => this.decisionPaths = null);
        return this.decisionPaths;
    }

    private IPathingStrategy CapturePathing =>
        this.decisionPaths != null && ReferenceEquals(this.decisionPaths.Inner, Game.Current.PathingStrategy)
            ? this.decisionPaths : Game.Current.PathingStrategy;

    public string LastBlockingReason { get; private set; }
    internal PendingApproach PendingTravel { get; private set; }

    // Valid only during this decision, before any command executes.
    internal sealed class PendingApproach
    {
        internal Tile Step { get; }
        private readonly Tile target;
        private readonly List<Army> movers;
        private readonly IPathingStrategy strategy;

        internal PendingApproach(Tile step, Tile target, List<Army> movers, CaptureDecisionPaths paths)
        {
            Step = step;
            this.target = target;
            this.movers = movers;
            strategy = paths != null && paths.IsOrderFree(movers) ? paths.Inner : null;
        }

        internal bool Blocks(Tile enemy, List<Army> armies, IPathingStrategy pathing)
        {
            if (strategy == null || strategy != pathing || armies.Count != movers.Count)
                return false;
            foreach (var army in movers)
                if (!armies.Contains(army)) return false;
            var movement = Game.Current.MovementCoordinator;
            if (target == enemy)
                return !movement.HasSufficientMovesAdjacentTile(armies, Step);

            // A different pursuit route may be cheaper. Only skip routing when
            // every possible first step is over budget, even ignoring obstacles.
            var map = World.Current.Map;
            var origin = armies[0];
            for (var x = Math.Max(0, origin.X - 1); x <= Math.Min(map.GetLength(0) - 1, origin.X + 1); x++)
            {
                for (var y = Math.Max(0, origin.Y - 1); y <= Math.Min(map.GetLength(1) - 1, origin.Y + 1); y++)
                {
                    if (x == origin.X && y == origin.Y) continue;
                    var next = map[x, y];
                    if (next?.Terrain == null || movement.HasSufficientMovesAdjacentTile(armies, next))
                        return false;
                }
            }

            return true;
        }
    }

    public CaptureModule(ArmyController armyController, IWismLogger logger)
        : this(armyController, null, GarrisonPolicy.None, logger)
    {
    }

    public CaptureModule(ArmyController armyController, CityController cityController, IWismLogger logger)
        : this(armyController, cityController, GarrisonPolicy.None, logger)
    {
    }

    public CaptureModule(ArmyController armyController, CityController cityController, GarrisonPolicy garrisonPolicy, IWismLogger logger)
        : this(armyController, cityController, garrisonPolicy, new CityTargetEvaluator(), new CombatEstimator(), logger)
    {
    }

    public CaptureModule(
        ArmyController armyController,
        CityController cityController,
        GarrisonPolicy garrisonPolicy,
        CityTargetEvaluator cityTargetEvaluator,
        CombatEstimator combatEstimator,
        IWismLogger logger)
    {
        this.armyController = armyController;
        this.cityController = cityController;
        this.garrisonPolicy = garrisonPolicy;
        this.cityTargetEvaluator = cityTargetEvaluator;
        this.combatEstimator = combatEstimator;
        this.logger = logger;
        this.shouldLog = logger != null &&
                         !string.Equals(logger.GetType().Name, "SilentWismLogger", StringComparison.Ordinal);
    }

    // A single stack can fall short of the normal odds even when enough
    // troops to fight several battles are already outside the same town.
    // Send one wave only. The next decision must inspect the surviving armies.
    internal IBid PlanSupportedAssault(World world, List<ICommandAction> commands)
    {
        var player = Game.Current.GetCurrentPlayer();
        if (player == null || player.IsHuman || player.IsDead || player.CityCount < 9 ||
            Game.Current.Players.Count(p => !p.IsDead) != 2 ||
            player.CityCount * 10 < world.GetCities().Count * 9)
            return null;

        var forces = player.GetArmies()
            .Where(a => IsUsableArmy(a) && a.MovesRemaining >= 2 && !a.IsDefending &&
                        !(a is Hero) && !a.CanFloat && !a.Tile.HasCity() && !a.Tile.IsTower())
            .GroupBy(a => a.Tile)
            .Select(g => g.ToList())
            .Where(group => group.Count >= Army.MaxArmies / 2)
            .ToList();
        if (forces.Count < 2) return null;

        var targets = world.GetCities().Where(c => c.Player != null && c.Player != player &&
            !c.Player.IsDead && c.Clan.ShortName != "Neutral").ToList();
        var invested = new List<City>();
        foreach (var city in targets)
        {
            var defenders = city.MusterArmies();
            if (defenders.Count == 0) continue;

            List<Army> first = null;
            Tile entry = null;
            double best = -1;
            int waves = 0, ready = 0;
            foreach (var group in forces)
            {
                if (!city.GetTiles().Any(t => t.IsNeighbor(group[0].Tile))) continue;
                var tile = FindAttackableCityTile(group, city);
                if (tile == null || tile.GetAttackParticipants(group).Count != group.Count) continue;

                waves++;
                ready += group.Count;
                var odds = combatEstimator.EstimateAttack(group, tile).WinProbability;
                if (odds <= best) continue;
                best = odds;
                first = group;
                entry = tile;
            }

            if (waves > 0) invested.Add(city);
            if (waves < 2 || ready * 2 < defenders.Count * 3) continue;
            LogInformation($"[Capture] Supported assault on ({city.Tile.X},{city.Tile.Y}) with {ready} ready in {waves} groups against {defenders.Count}.");
            AiUtilities.GenerateAttackCommands(armyController, first, commands, entry);
            return SiegeOrder(first, city);
        }
        // Stacks below the individual odds floor will never bid to approach.
        // Advance one fresh field group to a legal staging tile. Never count
        // this as support until the troops arrive with enough movement.
        // Reinforce a town already under siege before opening another front.
        var objectives = invested.Count == 0 ? targets : invested;
        var approaches = from wave in forces
                         where wave.All(a => a.MovesRemaining == a.Moves) &&
                               !targets.Any(c => c.GetTiles().Any(t => t.IsNeighbor(wave[0].Tile)))
                         from city in objectives
                         orderby ManhattanDistance(wave[0].Tile, city.Tile), wave.Count descending
                         select (wave, city);
        foreach (var (wave, city) in approaches.Take(4))
        {
            var position = AiUtilities.FindAttackPosition(city.Tile, wave, CapturePathing, logger);
            if (position == null || !city.GetTiles().Any(t => t.IsNeighbor(position))) continue;
            IList<Tile> path = null;
            if (!AiUtilities.TryApproach(Game.Current.PathingStrategy, wave, position, ref path) ||
                path == null || path.Count < 2 || path[path.Count - 1] != position) continue;
            var before = commands.Count;
            AiUtilities.GenerateMoveCommands(armyController, wave, commands, position, path, logger);
            if (commands.Count > before) return SiegeOrder(wave, city);
        }
        return null;
    }

    private IBid SiegeOrder(List<Army> armies, City city) =>
        new StrategicBid(armies, this, 0, "Siege", city.ShortName, targetX: city.X, targetY: city.Y,
            reason: "Reinforce or assault a defended city with assembled field troops.");

    public IEnumerable<IBid> GenerateBids(World world)
    {
        var bids = new List<IBid>();
        var player = Game.Current.GetCurrentPlayer();
        this.bidTargetByArmyKey.Clear();
        this.bidTargetCityByArmyKey.Clear();
        this.bidTargetCityByLeadArmyId.Clear();

        var cities = world.GetCities()
            .Where(c => c.Clan != player.Clan)
            .ToList();

        if (cities.Count == 0)
        {
            LogInformation("[Capture] No capturable cities found.");
            return bids;
        }

        if (shouldLog && Log.InformationEnabled)
        {
            LogInformation($"[Capture] Assessing {cities.Count} rival or neutral cities.");
        }

        var stacks = player.GetArmies()
            .Where(IsUsableArmy)
            .GroupBy(a => (a.Tile.X, a.Tile.Y));

        foreach (var group in stacks)
        {
            var stack = GetUsableSameTileArmies(this.garrisonPolicy.GetMobileArmies(group.ToList()));
            var continuing = stack.Count == 0;
            if (continuing)
            {
                if (group.Count() != 1 || !CanContinueExpansion(group.First())) continue;
                stack.Add(group.First());
            }

            var leader = stack[0];

            var candidates = CandidateCitiesForStack(leader.Tile, cities);
            if (continuing) candidates = candidates.Where(city => IsNearbyNeutral(leader, city)).ToList();
            var targetCity = FindBestCapturableCity(stack, candidates);
            if (targetCity == null)
            {
                if (shouldLog && Log.InformationEnabled)
                {
                    logger.LogInformation($"[Capture] No reachable cities found for stack at ({leader.Tile.X},{leader.Tile.Y}).");
                }

                continue;
            }

            var captureArmies = SelectDirectCaptureArmies(stack, targetCity);
            var bidArmies = captureArmies.Count > 0 ? captureArmies : SelectCityPressureArmies(stack);
            if (captureArmies.Count == 0 && bidArmies.Count >= 3 && stack.Count > bidArmies.Count &&
                player.Turn > 8 && !leader.Tile.HasCity() && targetCity.GetTiles().Any(t => t.IsNeighbor(leader.Tile)) &&
                targetCity.MusterArmies().Count >= 3)
            {
                var escort = stack.OfType<Hero>().FirstOrDefault(hero => hero.MovesRemaining < hero.Moves &&
                    hero.MovesRemaining >= 2 && !hero.IsDefending);
                if (escort != null) bidArmies.Add(escort);
            }
            var targetScore = this.cityTargetEvaluator.Score(bidArmies, targetCity);
            var utility = captureArmies.Count > 0
                ? ImmediateCaptureUtility + targetScore
                : targetScore;

            if (shouldLog && Log.InformationEnabled)
            {
                logger.LogInformation($"[Capture] Bidding {bidArmies.Count} army/armies at ({leader.Tile.X},{leader.Tile.Y}) to target city at ({targetCity.Tile.X},{targetCity.Tile.Y}) with utility {utility:0.000}.");
            }

            RememberBidTarget(bidArmies, targetCity);

            bids.Add(new StrategicBid(
                bidArmies,
                this,
                utility,
                targetCity.Clan == null || string.Equals(targetCity.Clan.ShortName, "Neutral", StringComparison.OrdinalIgnoreCase) ? "Expand" : "Siege",
                targetCity.ShortName,
                targetX: targetCity.X,
                targetY: targetCity.Y,
                reason: captureArmies.Count > 0
                    ? $"Adjacent legal capture of {targetCity.ShortName}."
                    : $"Best reachable city pressure target {targetCity.ShortName}."));
        }

        return bids;
    }

    // A fast expedition that just reached an idle outpost can continue
    // toward a nearby neutral before its movement refreshes. Routine guards
    // resume on the next turn. Do not lend this exception to other missions.
    private bool CanContinueExpansion(Army army)
    {
        if (army == null || army.IsDead || army.Player == null || cityController == null) return false;
        var city = army.Tile?.City;
        var player = army.Player;
        return city != null && city.Player == player && !GarrisonPolicy.IsHomeCity(city, player)
            && !(army is Hero) && !army.IsSpecial() && army.MovesRemaining > 0
            && army.MovesRemaining < army.Moves && city.Barracks != null
            && this.garrisonPolicy.HasRoomForExpedition(player)
            && (city.Barracks.ArmyInTraining == null
                ? ProductionModule.QuickLocalGuard(city) != null
                : city.Barracks.ArmyInTraining.TurnsToProduce == 1 &&
                  city.Barracks.ArmyInTraining.DestinationCity == null &&
                  ProductionModule.IsLandDefender(city.Barracks.ArmyInTraining.ArmyInfo) &&
                  !city.Barracks.ArmyInTraining.ArmyInfo.IsSpecial)
            && !this.garrisonPolicy.CanEnemyReachCity(city, player, 2);
    }

    private static bool IsNearbyNeutral(Army army, City target)
    {
        return target != null && (target.Clan == null ||
            string.Equals(target.Clan.ShortName, "Neutral", StringComparison.OrdinalIgnoreCase))
            && target.GetTiles().Any(tile => Math.Max(Math.Abs(tile.X - army.X), Math.Abs(tile.Y - army.Y)) <= army.MovesRemaining);
    }

    public IEnumerable<ICommandAction> GenerateCommands(List<Army> armies, World world)
    {
        LastBlockingReason = null;
        PendingTravel = null;
        var commands = new List<ICommandAction>();
        if (armies == null || armies.Count == 0)
        {
            LastBlockingReason = BlockedReasonCategories.NoSelectedAssets;
            return commands;
        }

        var mobile = GetUsableSameTileArmies(this.garrisonPolicy.GetMobileArmies(armies));
        if (mobile.Count == 0 && armies.Count == 1 && CanContinueExpansion(armies[0]) &&
            IsNearbyNeutral(armies[0], FindRememberedBidTarget(armies, world)))
        {
            var outpost = armies[0].Tile.City;
            if (outpost.Barracks.ArmyInTraining == null)
            {
                var guard = ProductionModule.QuickLocalGuard(outpost);
                commands.Add(new StartProductionCommand(cityController, outpost,
                    ModFactory.FindArmyInfo(guard.ArmyInfoName)));
                return commands;
            }
            mobile = GetUsableSameTileArmies(armies);
        }
        armies = mobile;
        if (armies.Count == 0)
        {
            LastBlockingReason = BlockedReasonCategories.NoSelectedAssets;
            return commands;
        }

        // 1) Snapshot current selection
        var current = Game.Current.ArmiesSelected()
            ? Game.Current.GetSelectedArmies()
            : new List<Army>();

        var army = armies[0];
        var target = FindRememberedBidTarget(armies, world);
        if (target == null)
        {
            var capturableCities = world.GetCities()
                .Where(c => c.Clan != army.Player.Clan)
                .OrderBy(c => this.cityTargetEvaluator.GetDistanceToCity(army.Tile, c))
                .ThenByDescending(c => c.Income + c.Defense)
                .ThenBy(c => c.ShortName)
                .Take(MaxCandidateCitiesPerStack)
                .ToList();

            target = FindBestCapturableCity(armies, capturableCities);
        }
        if (target == null)
        {
            LastBlockingReason = BlockedReasonCategories.TargetInvalidated;
            return commands;
        }

        var captureArmies = SelectDirectCaptureArmies(armies, target);
        if (captureArmies.Count > 0)
        {
            if (shouldLog && Log.InformationEnabled)
            {
                logger.LogInformation($"[Capture] Army capturing city at ({target.Tile.X},{target.Tile.Y})");
            }

            commands.Add(new CaptureCityCommand(cityController, army.Player, captureArmies, target));
            return commands;
        }

        if (armies.Count == 1 && !army.IsDefending && ShouldAssemble(armies, target))
        {
            commands.Add(new DefendCommand(armyController, armies));
            return commands;
        }

        var attackTile = FindAttackableCityTile(armies, target);

        // 2) If in range, generate full attack pipeline, then filter it
        if (attackTile != null)
        {
            var estimate = this.combatEstimator.EstimateAttack(armies, attackTile);
            var minimumWinProbability = GetMinimumCityAttackWinProbability(armies, target, estimate);
            if (estimate.DefenderCount > 0 && estimate.WinProbability < minimumWinProbability)
            {
                LastBlockingReason = BlockedReasonCategories.LowOddsCityAttack;
                if (shouldLog && Log.InformationEnabled)
                {
                    logger.LogInformation(
                        $"[Capture] Holding before low-odds city attack at ({attackTile.X},{attackTile.Y}); win probability {estimate.WinProbability:0.000}, required {minimumWinProbability:0.000}.");
                }

                return commands;
            }

            if (shouldLog && Log.InformationEnabled)
            {
                logger.LogInformation($"[Capture] Army attacking city tile at ({attackTile.X},{attackTile.Y})");
            }

            var raw = AiUtilities.GenerateAttackCommands(
                armyController, armies, new List<ICommandAction>(), attackTile);

            foreach (var cmd in raw)
            {
                // skip redundant select
                if (cmd is SelectArmyCommand sel
                    && sel.Armies.Count == current.Count
                    && !sel.Armies.Except(current).Any())
                {
                    LogInformation("[Capture] Skipping duplicate SelectArmyCommand");
                    continue;
                }

                commands.Add(cmd);
                if (cmd is SelectArmyCommand s)
                    current = s.Armies;
            }

            return commands;
        }

        // 3) Otherwise just move toward the city
        var attackPosition = AiUtilities.FindAttackPosition(
            target.Tile, armies, this.CapturePathing, logger);

        if (attackPosition != null)
        {
            if (attackPosition == army.Tile)
            {
                LastBlockingReason = BlockedReasonCategories.AlreadyAtAttackPosition;
                if (shouldLog && Log.InformationEnabled)
                {
                    logger.LogInformation($"[Capture] Stack is already at the best attack position for city at ({target.Tile.X},{target.Tile.Y}).");
                }

                return commands;
            }

            var blocker = FindEnemyBlockerOnRoute(armies, attackPosition, out var routeToAttackPosition);
            if (blocker != null)
            {
                if (!blocker.CanAttackHere(armies))
                {
                    LastBlockingReason = BlockedReasonCategories.InsufficientMoves;
                    return commands;
                }

                var estimate = this.combatEstimator.EstimateAttack(armies, blocker);
                if (estimate.WinProbability >= AiDifficultyPolicy.ForCurrentPlayer().BlockerAttackWinProbability)
                {
                    if (shouldLog && Log.InformationEnabled)
                    {
                        logger.LogInformation(
                            $"[Capture] Attacking enemy blocker at ({blocker.X},{blocker.Y}) on route to city with win probability {estimate.WinProbability:0.000}.");
                    }

                    commands.AddRange(AiUtilities.GenerateAttackCommands(
                        armyController,
                        armies,
                        new List<ICommandAction>(),
                        blocker));
                    return commands;
                }

                LastBlockingReason = BlockedReasonCategories.LowOddsBlocker;
                if (shouldLog && Log.InformationEnabled)
                {
                    logger.LogInformation(
                        $"[Capture] Holding before low-odds blocker at ({blocker.X},{blocker.Y}); win probability {estimate.WinProbability:0.000}.");
                }

                return commands;
            }

            if (shouldLog && Log.InformationEnabled)
            {
                logger.LogInformation($"[Capture] Army moving toward city at ({attackPosition.X},{attackPosition.Y})");
            }

            if (!AiUtilities.TryApproach(Game.Current.PathingStrategy, armies, attackPosition, ref routeToAttackPosition))
            {
                LastBlockingReason = BlockedReasonCategories.NoRoute;
                return commands;
            }

            AiUtilities.GenerateMoveCommands(armyController, armies, commands, attackPosition, routeToAttackPosition, logger);
            if (commands.Count == 0)
            {
                LastBlockingReason = ClassifyRouteFailure(armies, routeToAttackPosition);
                if (LastBlockingReason == BlockedReasonCategories.InsufficientMoves)
                    PendingTravel = new PendingApproach(routeToAttackPosition[1], target.Tile, armies, decisionPaths);
            }
        }
        else
        {
            LastBlockingReason = BlockedReasonCategories.NoRoute;
            if (shouldLog)
            {
                logger.LogWarning($"[Capture] Could not find valid attack position for city at ({target.Tile.X},{target.Tile.Y})");
            }
        }

        return commands;
    }

    private static string ClassifyRouteFailure(List<Army> armies, IList<Tile> path)
    {
        if (path == null)
        {
            return BlockedReasonCategories.NoRoute;
        }

        if (path.Count <= 1)
        {
            return BlockedReasonCategories.EmptyRoute;
        }

        var next = path[1];
        if (next != null && next.GetAllArmies().Any(army => army.Clan != armies[0].Clan))
        {
            return BlockedReasonCategories.EnemyBlocker;
        }

        if (next == null || !next.CanTraverseHere(armies))
        {
            return BlockedReasonCategories.BlockedNextStep;
        }

        var movableArmies = Game.Current.MovementCoordinator.GetArmiesWithApplicableMoves(armies, next);
        if (!Game.Current.MovementCoordinator.HasSufficientMovesAdjacentTile(movableArmies, next))
        {
            return BlockedReasonCategories.InsufficientMoves;
        }

        return BlockedReasonCategories.Unknown;
    }

    private void RememberBidTarget(List<Army> armies, City city)
    {
        if (armies != null && armies.Count > 0 && armies[0] != null && city != null)
        {
            this.bidTargetCityByLeadArmyId[armies[0].Id] = city;
        }

        var key = GetArmyKey(armies);
        if (!string.IsNullOrWhiteSpace(key) && city != null && !string.IsNullOrWhiteSpace(city.ShortName))
        {
            this.bidTargetByArmyKey[key] = city.ShortName;
            this.bidTargetCityByArmyKey[key] = city;
        }
    }

    private City FindRememberedBidTarget(List<Army> armies, World world)
    {
        if (armies == null || armies.Count == 0 || armies[0] == null)
        {
            return null;
        }

        var playerClan = armies[0].Player?.Clan;
        if (this.bidTargetCityByLeadArmyId.TryGetValue(armies[0].Id, out var leadRememberedCity) &&
            IsValidRememberedTarget(leadRememberedCity, playerClan))
        {
            return leadRememberedCity;
        }

        var key = GetArmyKey(armies);
        if (string.IsNullOrWhiteSpace(key))
        {
            return null;
        }

        if (this.bidTargetCityByArmyKey.TryGetValue(key, out var rememberedCity) &&
            IsValidRememberedTarget(rememberedCity, playerClan))
        {
            return rememberedCity;
        }

        if (!this.bidTargetByArmyKey.TryGetValue(key, out var cityShortName))
        {
            return null;
        }

        return world.GetCities()
            .FirstOrDefault(city =>
                IsValidRememberedTarget(city, playerClan) &&
                string.Equals(city.ShortName, cityShortName, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsValidRememberedTarget(City city, Clan playerClan)
    {
        return city != null &&
               city.Tile != null &&
               city.Clan != playerClan;
    }

    private static string GetArmyKey(IEnumerable<Army> armies)
    {
        if (armies == null)
        {
            return string.Empty;
        }

        return string.Join(",", armies
            .Where(army => army != null)
            .Select(army => army.Id)
            .OrderBy(id => id));
    }

    private List<City> CandidateCitiesForStack(Tile origin, List<City> cities)
    {
        if (origin == null || cities == null || cities.Count <= MaxCandidateCitiesPerStack)
        {
            return cities ?? new List<City>();
        }

        return cities
            .Where(city => city != null && city.Tile != null)
            .OrderBy(city => this.cityTargetEvaluator.GetDistanceToCity(origin, city))
            .ThenByDescending(city => city.Income + city.Defense)
            .ThenBy(city => city.ShortName)
            .Take(MaxCandidateCitiesPerStack)
            .ToList();
    }



    private City FindBestCapturableCity(List<Army> armies, List<City> cities)
    {
        armies = GetUsableSameTileArmies(armies);
        if (armies.Count == 0)
        {
            return null;
        }

        // Pressure is independent of the combat estimate. Only price the garrisons
        // needed to find the first legal order in the original priority order.
        var rankedCities = cities
            .Where(city => city?.Tile != null)
            .Select(city => new
            {
                City = city,
                Score = this.cityTargetEvaluator.Score(armies, city, out var distance),
                Distance = distance
            })
            .OrderByDescending(candidate => candidate.Score)
            .ThenBy(candidate => candidate.Distance)
            .ThenBy(candidate => candidate.City.ShortName);

        foreach (var candidate in rankedCities)
        {
            if (!CanPursueCity(armies, candidate.City) ||
                !CanQueueCityPressureCommand(armies, candidate.City))
            {
                continue;
            }

            if (shouldLog && Log.InformationEnabled)
            {
                logger.LogInformation($"[Capture] Considering city at ({candidate.City.Tile.X},{candidate.City.Tile.Y}) owned by {candidate.City.Clan?.ShortName ?? "Neutral"} with pressure {candidate.Score:0.000}.");
            }

            // A lone unit or a pair staging at home can lose to a capital while a
            // weaker town of the same opponent remains within marching range.
            var capital = candidate.City;
            if ((armies.Count == 1 || armies.Count == 2 && armies[0].Tile.City?.Player == armies[0].Player) &&
                armies.All(a => !(a is Hero) && !a.CanFloat) &&
                capital.Clan?.Player?.Capitol == capital && capital.Clan.Player.CityCount > 1 &&
                capital.GetCombatDefenseBonus() > 0 &&
                CombatEstimator.SortieOdds(armies, capital) is double odds &&
                odds < AiDifficultyPolicy.ForCurrentPlayer().CityAttackWinProbability)
            {
                foreach (var alternative in rankedCities)
                {
                    var town = alternative.City;
                    if (town == capital || town.Clan != capital.Clan || alternative.Distance > armies[0].Moves ||
                        !(CombatEstimator.SortieOdds(armies, town) is double otherOdds) ||
                        otherOdds < odds)
                        continue;

                    // Capped defense can hide the difference between a weaker wall
                    // with a mobile guard and a capital with a permanent garrison.
                    if (otherOdds == odds
                        ? town.GetCombatDefenseBonus() >= capital.GetCombatDefenseBonus()
                        : alternative.Score * otherOdds <= candidate.Score * odds)
                        continue;

                    if (CanPursueCity(armies, town) && CanQueueCityPressureCommand(armies, town))
                        return town;
                }
            }

            return candidate.City;
        }

        return null;
    }

    private static bool ShouldAssemble(List<Army> attackers, City target)
    {
        var army = attackers[0];
        var origin = army.Tile.City;
        if (origin == null || origin.Player != army.Player || army is Hero || army.CanFloat ||
            target.Clan?.Player == null || target.GetCombatDefenseBonus() <= 0 ||
            !(CombatEstimator.SingleGuardOdds(attackers, target) is double odds) ||
            odds >= AiDifficultyPolicy.ForCurrentPlayer().CityAttackWinProbability)
            return false;

        // Exploit a lightly held outpost while the capital is heavily guarded.
        if (target.Clan.Player.Capitol != target &&
            target.Clan.Player.Capitol?.MusterArmies().Count > 1 &&
            odds >= AiDifficultyPolicy.ForCurrentPlayer().EndgameCityAttackWinProbability)
            return false;

        var recruit = origin.Barracks?.ArmyInTraining;
        // Only wait for paid support due within two turns. Once a second
        // mobile unit joins, the formation can leave without the guard.
        if (recruit != null && recruit.DestinationCity == null && recruit.TurnsToProduce <= 2 &&
            ProductionModule.IsLandDefender(recruit.ArmyInfo)) return true;

        return army.Player.GetCities().Any(c => c.Barracks?.ArmiesToDeliver?.Any(a =>
                   a.DestinationCity == origin && a.TurnsToDeliver <= 2 &&
                   ProductionModule.IsLandDefender(a.ArmyInfo)) == true);
    }

    private bool CanQueueCityPressureCommand(List<Army> armies, City city)
    {
        armies = GetUsableSameTileArmies(armies);
        if (armies == null || armies.Count == 0 || city == null)
        {
            return false;
        }

        if (SelectDirectCaptureArmies(armies, city).Count > 0)
        {
            return true;
        }

        var attackTile = FindAttackableCityTile(armies, city);
        if (attackTile != null)
        {
            var estimate = this.combatEstimator.EstimateAttack(armies, attackTile);
            return estimate.DefenderCount == 0 ||
                   estimate.WinProbability >= GetMinimumCityAttackWinProbability(armies, city, estimate);
        }

        var attackPosition = AiUtilities.FindAttackPosition(
            city.Tile,
            armies,
            this.CapturePathing,
            logger);
        if (attackPosition == null || attackPosition == armies[0].Tile)
        {
            return false;
        }

        var blocker = FindEnemyBlockerOnRoute(armies, attackPosition, out var routeToAttackPosition);
        if (blocker != null)
        {
            return blocker.CanAttackHere(armies) &&
                   this.combatEstimator.EstimateAttack(armies, blocker).WinProbability >=
                   AiDifficultyPolicy.ForCurrentPlayer().BlockerAttackWinProbability;
        }

        return routeToAttackPosition != null && routeToAttackPosition.Count > 1;
    }

    private bool CanPursueCity(List<Army> armies, City city)
    {
        armies = GetUsableSameTileArmies(armies);
        if (armies == null || armies.Count == 0 || city == null)
        {
            return false;
        }

        if (SelectDirectCaptureArmies(armies, city).Count > 0)
        {
            return true;
        }

        // MusterArmy on any tile of this city returns the whole city's armies, so the enemy check
        // is shared by those tiles; HasArmies performs the same pruning MusterArmy would.
        var attackerClan = armies[0].Clan;
        bool? cityHasEnemy = null;
        var defenderTiles = new List<Tile>();
        foreach (var tile in city.GetTiles())
        {
            if (tile == null)
            {
                continue;
            }

            bool hasEnemy;
            if (tile.HasCity() && ReferenceEquals(tile.City, city))
            {
                cityHasEnemy ??= CityHasArmyOtherThan(city, attackerClan);
                hasEnemy = cityHasEnemy.Value;
            }
            else
            {
                hasEnemy = tile.MusterArmy().Any(army => army.Clan != attackerClan);
            }

            if (hasEnemy)
            {
                defenderTiles.Add(tile);
            }
        }
        if (defenderTiles.Count == 0)
        {
            return true;
        }

        // City tiles with the same terrain muster the same defenders.
        HashSet<string> evaluated = null;
        var bestWinProbability = 0.0;
        foreach (var tile in defenderTiles)
        {
            if (tile.HasCity() && ReferenceEquals(tile.City, city))
            {
                evaluated ??= new HashSet<string>();
                if (!evaluated.Add(tile.Terrain.ShortName)) continue;
            }

            var estimate = this.combatEstimator.EstimateAttack(armies, tile);
            bestWinProbability = Math.Max(bestWinProbability, estimate.WinProbability);
            if (estimate.WinProbability >= GetMinimumCityAttackWinProbability(armies, city, estimate))
            {
                return true;
            }
        }

        if (shouldLog && Log.InformationEnabled)
        {
            logger.LogInformation(
                $"[Capture] Skipping defended city at ({city.Tile.X},{city.Tile.Y}); best win probability {bestWinProbability:0.000}.");
        }

        return false;
    }

    private static bool CityHasArmyOtherThan(City city, Clan clan)
    {
        var tiles = city.GetTiles();
        var found = false;
        for (var i = 0; i < tiles.Length; i++)
        {
            // Prune every tile, as MusterArmy does, before reading.
            if (!tiles[i].HasArmies() || found)
            {
                continue;
            }

            var tileArmies = tiles[i].Armies;
            for (var j = 0; j < tileArmies.Count; j++)
            {
                if (tileArmies[j].Clan != clan)
                {
                    found = true;
                    break;
                }
            }
        }

        return found;
    }

    private static double GetMinimumCityAttackWinProbability(List<Army> armies, City city, CombatEstimate estimate)
    {
        var policy = AiDifficultyPolicy.ForCurrentPlayer();
        // Empire-wide superiority must not discount a weak replacement arriving alone.
        // Strong outnumbered forces can still qualify through the ordinary odds threshold.
        // A force of at least half a full stack retains the attritional finishing option.
        var assembledForce = estimate.AttackerCount >= estimate.DefenderCount ||
                             estimate.AttackerCount >= Army.MaxArmies / 2;
        return assembledForce && IsEndgameAssault(armies, city)
            ? policy.EndgameCityAttackWinProbability
            : policy.CityAttackWinProbability;
    }

    private static bool IsEndgameAssault(List<Army> armies, City city)
    {
        if (armies == null || armies.Count == 0 || city == null)
        {
            return false;
        }

        var player = armies[0].Player;
        var owner = city.Clan?.Player;
        if (player == null || owner == null || owner == player)
        {
            return false;
        }

        var ownerCityCount = owner.CityCount;
        if (ownerCityCount > 1)
        {
            return false;
        }

        return player.CityCount >= ownerCityCount + 2 ||
               player.ArmyCount >= owner.ArmyCount * 2;
    }

    private bool CanCaptureDirectly(List<Army> armies, City city)
    {
        return SelectDirectCaptureArmies(armies, city).Count > 0;
    }

    private List<Army> SelectDirectCaptureArmies(List<Army> armies, City city)
    {
        armies = GetUsableSameTileArmies(armies);
        if (this.cityController == null || armies == null || armies.Count == 0 || city?.Tile == null)
        {
            return new List<Army>();
        }

        var player = armies[0].Player;
        var origin = armies[0].Tile;
        if (player == null || origin == null || city.Clan == player.Clan)
        {
            return new List<Army>();
        }

        var cityTiles = city.GetTiles();
        return armies
            .Where(army => army.Player == player && army.Tile == origin)
            .Where(army => cityTiles.Any(tile =>
                tile != null &&
                origin.IsNeighbor(tile) &&
                tile.HasRoom(1) &&
                !tile.MusterArmy().Any(a => a.Clan != player.Clan) &&
                army.MovesRemaining >= tile.Terrain.MovementCost))
            .OrderBy(GetMobilityPriority)
            .ThenBy(army => army.Id)
            .Take(1)
            .ToList();
    }

    private static List<Army> SelectCityPressureArmies(List<Army> armies)
    {
        armies = GetUsableSameTileArmies(armies);
        if (armies.Count == 0)
        {
            return new List<Army>();
        }

        var combatArmies = armies
            .Where(army => !(army is Hero))
            .OrderByDescending(army => army.Strength + army.MovesRemaining)
            .ThenBy(army => army.Id)
            .ToList();

        return combatArmies.Count > 0 ? combatArmies : armies;
    }

    private static int GetMobilityPriority(Army army)
    {
        var priority = army.Strength + army.MovesRemaining;
        if (army is Hero)
        {
            priority += 100;
        }

        if (army.IsSpecial())
        {
            priority += 25;
        }

        return priority;
    }

    private Tile FindAttackableCityTile(List<Army> armies, City city)
    {
        armies = GetUsableSameTileArmies(armies);
        if (armies == null || armies.Count == 0 || city == null)
        {
            return null;
        }

        return city.GetTiles()
            .Where(tile => tile != null)
            .Where(tile => tile.CanAttackHere(armies) && AiUtilities.IsInAttackRange(armies, tile))
            .OrderBy(tile => AiUtilities.GetManhattanDistance(armies[0].Tile, tile))
            .ThenBy(tile => tile.X)
            .ThenBy(tile => tile.Y)
            .FirstOrDefault();
    }

    private Tile FindEnemyBlockerOnRoute(List<Army> armies, Tile destination, out IList<Tile> path)
    {
        path = null;
        armies = GetUsableSameTileArmies(armies);
        if (armies == null || armies.Count == 0 || destination == null)
        {
            return null;
        }

        // Inspect a combat route for an adjacent blocker, but never issue movement
        // along that hypothetical route. Ordinary movement must avoid hostile stacks.
        // Built-in routes step to an adjacent tile first, so with no adjacent hostile army
        // the combat route cannot yield a blocker and its search is skipped.
        if (!HasAdjacentRouteSteps() || HasAdjacentHostileArmy(World.Current.Map, armies[0]))
        {
            this.CapturePathing.FindShortestRoute(
                World.Current.Map, armies, destination, out var combatPath, out _, ignoreClan: true);
            if (combatPath != null && combatPath.Count > 1)
            {
                var next = combatPath[1];
                if (next.GetAllArmies().Any(defender => defender.Clan != armies[0].Clan) &&
                    AiUtilities.IsInAttackRange(armies, next))
                {
                    return next;
                }
            }
        }

        this.CapturePathing.FindShortestRoute(
            World.Current.Map, armies, destination, out path, out _, ignoreClan: false);
        return null;
    }

    private static bool HasAdjacentRouteSteps()
    {
        var strategy = Game.Current.PathingStrategy;
        return strategy != null && (strategy.GetType() == typeof(DijkstraPathingStrategy) ||
            strategy.GetType() == typeof(AStarPathingStrategy));
    }

    private static bool HasAdjacentHostileArmy(Tile[,] map, Army army)
    {
        if (map == null)
        {
            return true;
        }

        var clan = army.Clan;
        for (var dx = -1; dx <= 1; dx++)
        {
            for (var dy = -1; dy <= 1; dy++)
            {
                var x = army.X + dx;
                var y = army.Y + dy;
                if ((dx == 0 && dy == 0) || x < 0 || y < 0 || x >= map.GetLength(0) || y >= map.GetLength(1))
                {
                    continue;
                }

                var tile = map[x, y];
                if (tile != null && (HasHostile(tile.VisitingArmies, clan) || HasHostile(tile.Armies, clan)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool HasHostile(List<Army> armies, Clan clan)
    {
        if (armies == null)
        {
            return false;
        }

        for (var i = 0; i < armies.Count; i++)
        {
            if (armies[i].Clan != clan)
            {
                return true;
            }
        }

        return false;
    }

    private static List<Army> GetUsableSameTileArmies(IEnumerable<Army> armies)
    {
        if (armies == null)
        {
            return new List<Army>();
        }

        var usable = armies
            .Where(IsUsableArmy)
            .ToList();
        if (usable.Count == 0)
        {
            return usable;
        }

        var player = usable[0].Player;
        var tile = usable[0].Tile;
        return usable
            .Where(army => army.Player == player && army.Tile == tile)
            .ToList();
    }

    private static bool IsUsableArmy(Army army)
    {
        return army != null &&
               !army.IsDead &&
               army.Tile != null &&
               army.Player != null &&
               army.MovesRemaining > 0;
    }

    private int ManhattanDistance(Tile a, Tile b)
    {
        return Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y);
    }

    private void LogInformation(string message)
    {
        if (shouldLog && Log.InformationEnabled)
        {
            logger.LogInformation(message);
        }
    }

    private void LogWarning(string message)
    {
        if (shouldLog)
        {
            logger.LogWarning(message);
        }
    }
}


