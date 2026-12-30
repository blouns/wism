using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Wism.Client.AI.InfluenceMaps;
using Wism.Client.AI.Services;
using Wism.Client.AI.Strategic;
using Wism.Client.AI.Tactical;
using Wism.Client.Commands;
using Wism.Client.Commands.Armies;
using Wism.Client.Commands.Cities;
using Wism.Client.Common;
using Wism.Client.Core;
using Wism.Client.MapObjects;

namespace Wism.Client.AI.Framework
{
    public class AiController
    {
        internal IslandAssault IslandAssault { get; set; }

        private const int RepeatedCommandSignatureLimit = 2;

        private readonly IStrategicModule strategicModule;
        private readonly List<ITacticalModule> tacticalModules;
        private readonly List<ITurnModule> turnModules;
        private readonly IWismLogger logger;
        private readonly ISpatialAdvisor spatialAdvisor;
        private readonly Action<string, TimeSpan> timingSink;
        private readonly GarrisonPolicy garrisonPolicy;
        private readonly Dictionary<string, int> commandSignatureCounts = new Dictionary<string, int>();
        private readonly Dictionary<string, int> blockedBidCounts = new Dictionary<string, int>();
        private readonly Dictionary<string, CaptureDeparture> captureDepartures = new Dictionary<string, CaptureDeparture>();
        private readonly HashSet<int> waitedForAssembly = new HashSet<int>();
        private Game commandSignatureGame;
        private List<AiDecisionTrace> lastDecisionTraces = new List<AiDecisionTrace>();
        private string commandSignatureTurnContext;

        public AiController(IStrategicModule strategicModule, List<ITacticalModule> tacticalModules)
            : this(strategicModule, tacticalModules, new List<ITurnModule>(), null)
        {
        }

        public AiController(IStrategicModule strategicModule, List<ITacticalModule> tacticalModules, List<ITurnModule> turnModules)
            : this(strategicModule, tacticalModules, turnModules, null)
        {
        }

        public AiController(
            IStrategicModule strategicModule,
            List<ITacticalModule> tacticalModules,
            List<ITurnModule> turnModules,
            IWismLogger logger,
            ISpatialAdvisor spatialAdvisor = null,
            Action<string, TimeSpan> timingSink = null,
            GarrisonPolicy garrisonPolicy = null)
        {
            this.strategicModule = strategicModule;
            this.tacticalModules = tacticalModules ?? new List<ITacticalModule>();
            this.turnModules = turnModules ?? new List<ITurnModule>();
            this.logger = logger;
            this.spatialAdvisor = spatialAdvisor ?? new ForwardFeedInfluenceMap();
            this.timingSink = timingSink;
            this.garrisonPolicy = garrisonPolicy;
        }

        /// <summary>
        ///     The shared, terrain-aware spatial advisor (forward-feed influence map). It is
        ///     refreshed exactly once per AI turn in <see cref="ExecuteTurnAndReturnCommands"/>;
        ///     strategic and tactical modules read this single cached instance.
        /// </summary>
        public ISpatialAdvisor SpatialAdvisor => this.spatialAdvisor;

        public IEnumerable<IBid> GetBids(World world)
        {
            foreach (var module in tacticalModules)
            {
                foreach (var bid in ModuleBids(module, world))
                {
                    yield return bid;
                }
            }
        }

        private List<IBid> ModuleBids(ITacticalModule module, World world)
        {
            List<IBid> generated = null;
            Measure("tactical-bid-generation:" + module.GetType().Name,
                () => generated = module.GenerateBids(world)?.ToList() ?? new List<IBid>());
            return generated;
        }

        public IReadOnlyList<AiDecisionTrace> LastDecisionTraces => lastDecisionTraces;

        public List<ICommandAction> ExecuteTurnAndReturnCommands(World world)
        {
            using (Wism.Client.Diagnostics.PerformanceProbe.Measure("ai-plan-total"))
            using (Wism.Client.AI.Services.CombatEstimator.BeginDecision())
            {
                var commands = new List<ICommandAction>();
                foreach (var _ in PlanSteps(world, commands, false)) { }
                return commands;
            }
        }

        // The board belongs to one decision until its iterator is disposed.
        // Only instance-owned planning data can survive a suspension.
        internal IEnumerable<bool> PlanSteps(World world, List<ICommandAction> commands, bool incremental)
        {
            using (this.garrisonPolicy?.BeginDecision())
            {
                var captureScopes = new List<IDisposable>();
                try
                {
                    foreach (var capture in this.tacticalModules.OfType<CaptureModule>().Distinct())
                        captureScopes.Add(capture.BeginDecisionPaths());
                    foreach (var step in PlanCommands(world, commands, incremental))
                        yield return step;
                }
                finally
                {
                    for (var index = captureScopes.Count - 1; index >= 0; index--)
                        captureScopes[index]?.Dispose();
                }
            }
        }

        // Resolve a potentially decisive assault before issuing unrelated
        // orders. The next decision checks actual ownership even if we lost.
        private static bool CouldTakeLastEnemyCity(AttackOnceCommand attack)
        {
            if (Game.Current.IgnoreGameOver) return false;
            var target = World.Current.Map[attack.X, attack.Y].City;
            if (target == null) return false;
            var player = Game.Current.GetCurrentPlayer();
            var remaining = Game.Current.Players.Where(p => p != player && !p.IsDead)
                .SelectMany(p => p.GetCities()).Take(2).ToList();
            return remaining.Count == 1 && remaining[0] == target;
        }

        private static bool AllRivalsAwaitElimination(Game game)
        {
            if (game.IgnoreGameOver || (game.GameState != GameState.Ready &&
                game.GameState != GameState.SelectedArmy))
                return false;
            var current = game.GetCurrentPlayer();
            var pending = false;
            foreach (var rival in game.Players)
            {
                if (rival == current || rival.IsDead) continue;
                if (rival.GetCities().Count > 0) return false;
                pending = true;
            }
            return pending && current != null && current.GetCities().Count > 0;
        }

        private IEnumerable<bool> PlanCommands(World world, List<ICommandAction> commands, bool incremental)
        {
            var traces = new List<AiDecisionTrace>();
            // Let the provider queue its normal EndTurn. Only the engine can
            // eliminate the remaining cityless players and resolve victory.
            if (Game.Current.GameState == GameState.GameOver || AllRivalsAwaitElimination(Game.Current))
            {
                this.lastDecisionTraces = traces;
                yield break;
            }
            if (IslandAssault?.TryPlan(world, commands) == true)
            {
                this.lastDecisionTraces = traces;
                yield break;
            }
            LogDecisionStart(world);

            // Refresh the shared spatial picture once, before any module reads it (A2). All
            // downstream strategic/tactical consumers query this single cached flood per turn.
            Measure("spatial-advisor-update", () => this.spatialAdvisor.Update());

            Measure("strategic-goal-update", () => strategicModule.UpdateGoals(world));

            foreach (var module in turnModules)
            {
                List<ICommandAction> generated = null;
                Measure("turn-module-generation", () =>
                {
                    generated = module.GenerateCommands(world)?.ToList() ?? new List<ICommandAction>();
                });
                LogTurnModuleCommands(module, generated);
                if (generated.Count > 0)
                {
                    commands.AddRange(generated);
                }
            }

            List<IBid> bids = null;
            if (incremental)
            {
                bids = new List<IBid>();
                foreach (var module in tacticalModules)
                {
                    yield return true;
                    bids.AddRange(ModuleBids(module, world));
                }
                yield return true;
            }
            else
            {
                Measure("tactical-bid-generation", () => bids = GetBids(world).ToList());
            }
            LogBids("Candidate", bids);
            if (!bids.Any(b => b.Module is CaptureModule))
            {
                var capture = tacticalModules.OfType<CaptureModule>().FirstOrDefault();
                if (capture != null)
                {
                    var orders = new List<ICommandAction>();
                    var siege = capture.PlanSupportedAssault(world, orders);
                    if (siege != null && SuppressRepeatedCommandBatch(siege, orders).Count != 0)
                    {
                        commands.AddRange(orders);
                        traces.Add(CreateTrace(siege, orders, orders.Count, world));
                        this.lastDecisionTraces = traces;
                        LogDecisionComplete(commands);
                        yield break;
                    }
                }
            }
            if (bids.Count == 0)
            {
                LogDecisionComplete(commands);
                yield break;
            }

            Measure("strategic-asset-allocation", () => strategicModule.AllocateAssets(bids));

            var winningBids = ((strategicModule as IAcceptedBidProvider)?.GetAcceptedBids() ?? bids).ToList();
            LogAcceptedBids(winningBids, bids);

            var winningBidSet = new HashSet<IBid>(winningBids);
            var commandBids = OrderCommandBidsForRecovery(winningBids, bids, winningBidSet).ToList();
            var reservedArmyIds = new HashSet<int>();
            var departingArmyIds = new HashSet<int>();
            var armyIdsWaitingForSearch = new HashSet<int>();
            var rallies = new List<MoveOnceCommand>();
            Dictionary<(int X, int Y), int> rallyArrivals = null;
            var marches = new List<MoveOnceCommand>();
            var travelers = new List<(IBid Bid, List<ICommandAction> Orders, int Trace)>();
            Dictionary<int, CaptureModule.PendingApproach> waitingForCapture = null;

            foreach (var bid in commandBids)
            {
                if (HasReservedArmy(bid, reservedArmyIds))
                {
                    continue;
                }

                List<ICommandAction> generated = null;
                var bidModuleName = bid.Module?.GetType().Name ?? "Unknown";
                var isWinningBid = winningBidSet.Contains(bid);
                if (Log.InformationEnabled && !isWinningBid)
                {
                    logger?.LogInformation(
                        $"[Adapta] Trying fallback bid module={bidModuleName} utility={bid.Utility:0.000} armies={DescribeArmies(bid.Armies)}.");
                }

                Measure(
                    "accepted-bid-command-generation",
                    () =>
                    {
                        if (!isWinningBid && waitingForCapture != null && bid.Module is ExterminationModule pursuit &&
                            bid.Armies.Count > 0 && waitingForCapture.TryGetValue(bid.Armies[0].Id, out var approach))
                            generated = pursuit.GenerateFallback(bid.Armies, world, approach).ToList();
                        else
                            generated = bid.Module.GenerateCommands(bid.Armies, world)?.ToList() ?? new List<ICommandAction>();
                    },
                    "accepted-bid-command-generation:" + bidModuleName);
                if (!isWinningBid && bid.Module is ExterminationModule &&
                    HasReservedArmy(bid, armyIdsWaitingForSearch) && generated.Any(command => command is MoveOnceCommand))
                {
                    logger?.LogInformation("[Adapta] Skipping pursuit fallback while the stack waits for movement to continue its search.");
                    continue;
                }

                if (!isWinningBid && bid.Module is CaptureModule &&
                    HasReservedArmy(bid, armyIdsWaitingForSearch) &&
                    generated.Any(command => command is MoveOnceCommand) &&
                    generated.All(command => command is MoveOnceCommand ||
                        command is SelectArmyCommand || command is DeselectArmyCommand))
                {
                    // Suppress only travel plus selection housekeeping. Keep any batch
                    // containing capture, combat, or another actionable command intact.
                    logger?.LogInformation("[Adapta] Skipping capture travel fallback while the stack waits for movement to continue its search.");
                    continue;
                }

                // A blocked search can still yield to a completed rendezvous, but
                // don't spend the remaining movement undoing this turn's approach.
                if (!isWinningBid && bid.Module is RallyModule &&
                    HasReservedArmy(bid, armyIdsWaitingForSearch) &&
                    generated.OfType<MoveOnceCommand>().Any(ReversesSearchWithoutJoining))
                    continue;

                if (bid.Module is RallyModule && rallyPaths.Count > 0 &&
                    generated.OfType<MoveOnceCommand>().Any(RetracesRally))
                    continue;

                // Bids describe the board before this batch executes. An immediate
                // merge must not be undone by a receiver's already-stale departure.
                var rallyReceivers = GetImmediateRallyReceivers(bid, generated, world);
                // A prior one-step rally can fill a destination before this order starts.
                // Leave other bids available. Count only orders retained in this batch.
                if (rallyArrivals != null && bid.Module is RallyModule &&
                    generated.OfType<MoveOnceCommand>().Any(move =>
                        rallyArrivals.TryGetValue((move.X, move.Y), out var incoming) &&
                        !world.Map[move.X, move.Y].HasRoom(incoming + move.Armies.Count)))
                    continue;

                if (rallyReceivers.Any(army => departingArmyIds.Contains(army.Id)))
                {
                    continue;
                }

                if (!isWinningBid && bid.Module is ExterminationModule &&
                    waitingForCapture != null && TurnsAwayFromCapture(generated, waitingForCapture))
                {
                    logger?.LogInformation("[Adapta] Waiting for movement to continue the city approach.");
                    continue;
                }

                // Reconsider travel each decision. Never delay an actual attack or relief order.
                if ((bid.Module is CaptureModule || bid.Module is ExterminationModule || bid.Module is RallyModule) &&
                    !generated.Any(c => c is AttackOnceCommand || c is CaptureCityCommand) &&
                    generated.OfType<MoveOnceCommand>().Any(m => WaitForPartner(m, commands) ||
                        ((bid.Module is CaptureModule || bid.Module is RallyModule) &&
                         LeavesSiegeForCoveredObjective(m, bid.Module is RallyModule)) ||
                        (!(bid.Module is RallyModule) && IsDistantUnderstrengthAssault(m))))
                    continue;
                var generatedBeforeSuppression = generated.Count;
                generated = SuppressRepeatedCommandBatch(bid, generated);
                LogBidCommands(bid, generated);
                var trace = CreateTrace(bid, generated, generatedBeforeSuppression, world);
                traces.Add(trace);
                if (isWinningBid && bid.Module is SearchModule &&
                    trace.BlockingReason == BlockedReasonCategories.InsufficientMoves)
                {
                    // The destination is still viable next turn. Keep the search ahead of
                    // distant pursuit on each decision while allowing actionable alternatives.
                    ReserveArmies(bid, armyIdsWaitingForSearch);
                    continue;
                }

                if (isWinningBid && bid.Module is CaptureModule capture &&
                    trace.BlockingReason == BlockedReasonCategories.InsufficientMoves &&
                    capture.PendingTravel != null)
                {
                    // Reconsider this route with fresh movement. A blocked-bid penalty
                    // would put pursuit first on the next decision of this same turn.
                    if (waitingForCapture == null) waitingForCapture = new Dictionary<int, CaptureModule.PendingApproach>();
                    foreach (var army in bid.Armies) waitingForCapture[army.Id] = capture.PendingTravel;
                    continue;
                }

                UpdateBlockedBidMemory(bid, trace);
                if (generated.Count > 0)
                {
                    foreach (var move in generated.OfType<MoveOnceCommand>())
                    {
                        if (bid.Module is RallyModule)
                        {
                            if (rallyReceivers.Count >= 2) rallies.Add(move);
                            if (move.Path?.Count > 2)
                                rallyPaths[DescribeArmyIds(move.Armies)] = move.Path.ToArray();
                            if (move.Path?.Count == 2 && move.Path[1] == world.Map[move.X, move.Y])
                            {
                                rallyArrivals ??= new Dictionary<(int X, int Y), int>();
                                var destination = (move.X, move.Y);
                                rallyArrivals.TryGetValue(destination, out var priorCount);
                                rallyArrivals[destination] = priorCount + move.Armies.Count;
                            }
                        }
                        if (bid.Module is CaptureModule && move.Armies.Count >= 3 && !move.Armies.Any(a => a is Hero))
                            marches.Add(move);
                        if ((bid.Module is SearchModule || bid.Module is CaptureModule) &&
                            move.Armies.Count == 1 && move.Armies[0] is Hero hero && hero.Player.Turn > 8 &&
                            hero.MovesRemaining == hero.Moves && !hero.Tile.HasCity() && !hero.IsDefending &&
                            !hero.CanFly && !hero.Tile.HasLocation() &&
                            generated.Count == 3 && generated[0] is SelectArmyCommand &&
                            generated[1] == move && generated[2] is DeselectArmyCommand)
                            travelers.Add((bid, generated, traces.Count - 1));
                    }
                    if (bid.Module is SearchModule)
                        foreach (var search in generated.OfType<MoveOnceCommand>())
                            if (search.Path?.Count > 1)
                                searchPaths[DescribeArmyIds(search.Armies)] = search.Path.ToArray();
                    RememberCaptureDeparture(bid, generated);
                    commands.AddRange(generated);
                    ReserveArmies(bid, reservedArmyIds);
                    foreach (var action in generated.OfType<ArmyCommand>())
                        if (action is MoveOnceCommand || action is AttackOnceCommand)
                            foreach (var army in action.Armies)
                                departingArmyIds.Add(army.Id);
                    foreach (var receiver in rallyReceivers)
                        reservedArmyIds.Add(receiver.Id);
                    if (generated.OfType<AttackOnceCommand>().Any(CouldTakeLastEnemyCity)) break;
                }
            }

            // Only one escort can take the spare place. Count and describe the final
            // order, never a trip that was withdrawn or replaced by support.
            foreach (var travel in travelers)
            {
                var order = (MoveOnceCommand)travel.Orders[1];
                var hero = (Hero)order.Armies[0];
                var signature = CreateCommandBatchSignature(travel.Bid, travel.Orders);
                var joined = AssaultSupport.TryJoin(order, marches, world);
                if (!joined && (waitedForAssembly.Contains(hero.Id) ||
                    !AssaultSupport.WaitForRally(hero, rallies, world))) continue;

                commandSignatureCounts[signature]--;
                RememberCaptureDeparture(travel.Bid, new List<ICommandAction>());
                var issue = joined && SuppressRepeatedCommandBatch(travel.Bid, travel.Orders).Count > 0;
                if (!issue)
                {
                    commands.RemoveAll(c => travel.Orders.Contains(c));
                    waitedForAssembly.Add(hero.Id);
                }

                var prior = traces[travel.Trace];
                traces[travel.Trace] = new AiDecisionTrace("Support", prior.ModuleName, prior.Score,
                    joined ? $"({order.X},{order.Y})" : "Rally", "Coordinate assault", prior.ArmyIds,
                    issue ? prior.CommandNames : Array.Empty<string>(), issue ? "executed" : "blocked",
                    issue ? null : joined ? "RepeatedOrder" : "WaitingForAssembly");
                if (joined) break;
            }
            lastDecisionTraces = traces;
            LogDecisionComplete(commands);
        }

        // Re-evaluate from the board on every batch. The nearby siege can use a
        // lone reinforcement even when another expedition wins the capture bid.
        private static bool LeavesSiegeForCoveredObjective(MoveOnceCommand move, bool rally)
        {
            if (move.Armies.Count != 1) return false;
            var unit = move.Armies[0];
            if (unit is Hero || unit.Player.Turn <= 8) return false;

            var destination = World.Current.Map[move.X, move.Y];
            var distant = Math.Max(Math.Abs(move.X - unit.X), Math.Abs(move.Y - unit.Y)) > unit.Moves;
            if (!distant && !rally || unit.Tile.IsNeighbor(destination)) return false;
            var atHome = unit.Tile.City?.Player == unit.Player;

            foreach (var rival in Game.Current.Players)
            {
                if (rival == unit.Player || rival.IsDead) continue;
                foreach (var city in rival.GetCities())
                {
                    var atFront = city.GetTiles().Any(t => t.IsNeighbor(unit.Tile));
                    if (!atFront && (!atHome ||
                        Math.Max(Math.Abs(city.X - unit.X), Math.Abs(city.Y - unit.Y)) > unit.Moves)) continue;

                    // Don't feed units into overwhelming defenses. Only hold
                    // position against a garrison a pair of peers could match.
                    var defense = city.MusterArmies().Sum(a => a.Strength);
                    if (defense <= 0 || defense > 2 * unit.Strength) continue;
                    if (rally && atFront && (distant || destination.City?.Player == unit.Player)) return true;

                    // A rally fallback can pull the same unit away as a neutral
                    // capture bid. Leave that expedition to the stronger nearby hero.
                    if (rally && Math.Max(Math.Abs(city.X - move.X), Math.Abs(city.Y - move.Y)) <= unit.Moves)
                        continue;
                    if (!unit.Player.GetArmies().Any(a => a is Hero && !a.IsDead && a.Tile != null &&
                        a.Strength > unit.Strength &&
                        Math.Max(Math.Abs(a.X - move.X), Math.Abs(a.Y - move.Y)) <= a.Moves / 2)) continue;
                    if (rally || World.Current.GetCities().Any(c =>
                        (c.Clan == null || c.Clan.ShortName == "Neutral") &&
                        c.GetTiles().Any(t => t.IsNeighbor(destination)))) return true;
                }
            }
            return false;
        }

        private static bool IsDistantUnderstrengthAssault(MoveOnceCommand move)
        {
            var group = move.Armies;
            if (group.Count == 0 || group.Count >= Army.MaxArmies / 2 || group.Any(a => a is Hero))
                return false;
            var leader = group[0];
            if (leader.Player.Turn <= 8 ||
                Math.Max(Math.Abs(move.X - leader.X), Math.Abs(move.Y - leader.Y)) <= leader.Moves)
                return false;
            foreach (var rival in Game.Current.Players)
            {
                if (rival == leader.Player || rival.IsDead) continue;
                var cities = rival.GetCities();
                if (cities.Count != 1 || !cities[0].GetTiles().Any(t => t.IsNeighbor(World.Current.Map[move.X, move.Y]))) continue;
                var strength = group.Sum(a => a.Strength);
                if (strength >= cities[0].MusterArmies().Sum(a => a.Strength)) return false;
                // A garrison is not an assault force. Count only field armies or
                // a stronger local recruit already paid for and due next turn.
                return leader.Player.GetArmies().Any(a => a.Strength > strength && !a.IsDead &&
                        a.Tile != null && !a.Tile.HasCity() && !a.IsDefending &&
                        Math.Max(Math.Abs(a.X - move.X), Math.Abs(a.Y - move.Y)) <= a.Moves &&
                        CanReachAssembly(a, World.Current.Map[move.X, move.Y])) ||
                    leader.Player.GetCities().Any(source =>
                    {
                        var recruit = source.Barracks.ArmyInTraining;
                        return recruit != null && recruit.Strength > strength && recruit.TurnsToProduce == 1 &&
                            (recruit.DestinationCity == null || recruit.DestinationCity == source) &&
                            Math.Max(Math.Abs(source.X - move.X), Math.Abs(source.Y - move.Y)) <= recruit.Moves;
                    });
            }
            return false;
        }

        private static bool CanReachAssembly(Army army, Tile front)
        {
            if (army.Tile == front) return true;
            Game.Current.PathingStrategy.FindShortestRoute(World.Current.Map, new List<Army> { army },
                front, out var path, out _, ignoreClan: false);
            return path != null && path.Count > 1 && path[0] == army.Tile &&
                   path[path.Count - 1] == front && path.Skip(1).Sum(army.GetEffectiveMovementCost) <= army.Moves;
        }

        private bool WaitForPartner(MoveOnceCommand move, List<ICommandAction> commands)
        {
            if (move.Armies.Count != 1 || garrisonPolicy == null) return false;
            var unit = move.Armies[0];
            var city = unit.Tile?.City;
            if (city == null || city.Player != unit.Player || unit is Hero || unit.Player.Turn <= 8 ||
                unit.MovesRemaining != unit.Moves || unit.Tile.IsNeighbor(World.Current.Map[move.X, move.Y]))
                return false;
            var stack = unit.Tile.GetAllArmies().ToList();
            if (stack.Count < 2 || garrisonPolicy.GetMobileArmies(stack).Count != 1) return false;
            var project = city.Barracks.ArmyInTraining;
            var due = project != null
                ? project.TurnsToProduce == 1 && (project.DestinationCity == null || project.DestinationCity == city)
                : commands.OfType<StartProductionCommand>().Any(c => c.ProductionCity == city &&
                    (c.DestinationCity == null || c.DestinationCity == city) &&
                    city.Barracks.GetProductionKinds().Any(p => p.ArmyInfoName == c.ArmyInfo.ShortName && p.TurnsToProduce == 1));
            return due && Game.Current.Players.Any(rival => rival != unit.Player && !rival.IsDead &&
                rival.GetCities().Count == 1 && rival.GetCities().Any(target =>
                    Math.Max(Math.Abs(target.X - unit.X), Math.Abs(target.Y - unit.Y)) <= unit.Moves &&
                    target.MusterArmies().Count > 0));
        }

        private List<Army> GetImmediateRallyReceivers(IBid bid, List<ICommandAction> commands, World world)
        {
            var receivers = new List<Army>();
            if (!(bid.Module is RallyModule) || world?.Map == null)
                return receivers;

            foreach (var move in commands.OfType<MoveOnceCommand>())
            {
                if (move.Armies == null || move.Armies.Count == 0 || move.Armies[0].Tile == null ||
                    move.X < 0 || move.Y < 0 || move.X >= world.Map.GetLength(0) || move.Y >= world.Map.GetLength(1))
                    continue;
                var target = world.Map[move.X, move.Y];
                if (AiUtilities.GetManhattanDistance(move.Armies[0].Tile, target) != 1)
                    continue;

                var residents = target.GetAllArmies()
                    .Where(army => !army.IsDead && army.Player == move.Armies[0].Player).ToList();
                receivers.AddRange(this.garrisonPolicy?.GetMobileArmies(residents) ?? residents);
            }

            // This reservation lasts only for this command batch. The next decision
            // sees the actual arrival (or failure), without retaining stale missions.
            return receivers.GroupBy(army => army.Id).Select(group => group.First()).ToList();
        }

        private IEnumerable<IBid> OrderCommandBidsForRecovery(
            List<IBid> winningBids,
            List<IBid> bids,
            HashSet<IBid> winningBidSet)
        {
            EnsureTurnContext();

            var ordered = winningBids
                .Concat(bids
                    .Where(bid => !winningBidSet.Contains(bid))
                    .OrderByDescending(bid => bid.Utility)
                    .ThenBy(bid => bid.Armies?.Where(army => army != null).Select(army => army.Id).DefaultIfEmpty(int.MaxValue).Min()))
                .Select((bid, index) => new
                {
                    Bid = bid,
                    Index = index,
                    BlockedCount = GetBlockedBidCount(bid)
                });

            var recoveryOrder = ordered
                .OrderBy(item => item.BlockedCount > 0 ? 1 : 0)
                .ThenBy(item => item.Index)
                .Select(item => item.Bid);
            return PreferCaptureContinuation(recoveryOrder, bids);
        }

        private IEnumerable<IBid> PreferCaptureContinuation(IEnumerable<IBid> ordered, List<IBid> bids)
        {
            var emitted = new HashSet<IBid>();
            foreach (var bid in ordered)
            {
                var continuation = FindCaptureContinuation(bid, bids);
                if (continuation != null && emitted.Add(continuation))
                {
                    // Try the existing, freshly generated Capture bid first. It still
                    // passes normal command generation, suppression and reservation.
                    // If it cannot act, the original Rally bid remains next in line.
                    yield return continuation;
                }

                if (emitted.Add(bid))
                {
                    yield return bid;
                }
            }
        }

        private IBid FindCaptureContinuation(IBid bid, List<IBid> bids)
        {
            if (!(bid?.Module is RallyModule) || !(bid is IStrategicBidMetadata rally) ||
                bid.Armies == null || bid.Armies.Count == 0)
            {
                return null;
            }

            var key = DescribeArmyIds(bid.Armies);
            if (!captureDepartures.TryGetValue(key, out var departure) ||
                departure.Move.Result == Wism.Client.Controllers.ActionState.NotStarted ||
                rally.TargetX != departure.Origin.X || rally.TargetY != departure.Origin.Y ||
                departure.Origin == departure.Destination ||
                departure.TargetCity.Player != departure.TargetOwner ||
                bid.Armies.Any(army => army == null || army.IsDead ||
                    army.Player != departure.Player || army.Tile != departure.Destination ||
                    army.MovesRemaining >= departure.StartMoves[army.Id]) ||
                DescribeArmyIds(departure.Origin.GetAllArmies()
                    .Where(army => !army.IsDead && army.Player == departure.Player).ToList()) != departure.ReceiverIds)
            {
                return null;
            }

            // A newly legal target or changed moving group does not inherit the
            // previous approach. Current Capture bidding has already rechecked
            // target ownership, combat odds, route and available mobile assets.
            return bids.FirstOrDefault(candidate => candidate.Module is CaptureModule &&
                DescribeArmyIds(candidate.Armies) == key &&
                candidate is IStrategicBidMetadata target &&
                target.TargetCityShortName == departure.TargetCity.ShortName);
        }

        private void RememberCaptureDeparture(IBid bid, List<ICommandAction> commands)
        {
            // A different issued task retires the old observation conservatively.
            // Only execution of the new move can qualify its replacement.
            var issuedArmyIds = new HashSet<int>((bid?.Armies ?? new List<Army>())
                .Where(army => army != null).Select(army => army.Id));
            foreach (var oldKey in captureDepartures.Where(pair =>
                pair.Value.StartMoves.Keys.Any(issuedArmyIds.Contains)).Select(pair => pair.Key).ToList())
            {
                captureDepartures.Remove(oldKey);
            }

            if (!(bid?.Module is CaptureModule) || !(bid is IStrategicBidMetadata metadata) ||
                string.IsNullOrEmpty(metadata.TargetCityShortName))
            {
                return;
            }

            var moves = commands.OfType<MoveOnceCommand>().ToList();
            if (moves.Count != 1 || moves[0].Armies == null || moves[0].Armies.Count == 0 ||
                DescribeArmyIds(moves[0].Armies) != DescribeArmyIds(bid.Armies))
            {
                return;
            }

            var move = moves[0];
            var origin = move.Armies[0].Tile;
            var player = move.Armies[0].Player;
            var target = World.Current.GetCities().FirstOrDefault(city =>
                city.ShortName == metadata.TargetCityShortName);
            if (target == null || origin == null || move.Path == null || move.Path.Count < 2 ||
                move.Path[0] != origin || move.Path[1] == null || move.Armies.Any(army =>
                army == null || army.IsDead || army.Tile != origin || army.Player != player))
            {
                return;
            }

            var ids = new HashSet<int>(move.Armies.Select(army => army.Id));
            captureDepartures[DescribeArmyIds(move.Armies)] = new CaptureDeparture
            {
                Move = move,
                Origin = origin,
                // Copy the actual next tile before execution mutates Path.
                // X/Y can name a distant final target, not this departure step.
                Destination = move.Path[1],
                TargetCity = target,
                TargetOwner = target.Player,
                Player = player,
                StartMoves = move.Armies.ToDictionary(army => army.Id, army => army.MovesRemaining),
                ReceiverIds = DescribeArmyIds(origin.GetAllArmies()
                    .Where(army => !army.IsDead && army.Player == player && !ids.Contains(army.Id)).ToList())
            };
        }

        private sealed class CaptureDeparture
        {
            public MoveOnceCommand Move;
            public Tile Origin;
            public Tile Destination;
            public City TargetCity;
            public Player TargetOwner;
            public Player Player;
            public Dictionary<int, int> StartMoves;
            public string ReceiverIds;
        }

        private void Measure(string name, Action action, string secondaryName = null)
        {
            using (Wism.Client.Diagnostics.PerformanceProbe.Measure(secondaryName ?? name))
            {
            if (this.timingSink == null)
            {
                action();
                return;
            }

            var stopwatch = Stopwatch.StartNew();
            try
            {
                action();
            }
            finally
            {
                stopwatch.Stop();
                this.timingSink(name, stopwatch.Elapsed);
                if (!string.IsNullOrWhiteSpace(secondaryName))
                {
                    this.timingSink(secondaryName, stopwatch.Elapsed);
                }
            }
            }
        }

        private static AiDecisionTrace CreateTrace(
            IBid bid,
            List<ICommandAction> commands,
            int generatedBeforeSuppression,
            World world)
        {
            var metadata = bid as IStrategicBidMetadata;
            var outcome = commands != null && commands.Count > 0 ? "executed" : "blocked";
            var blockingReason = outcome == "blocked"
                ? ClassifyBlockingReason(bid, generatedBeforeSuppression, world)
                : null;
            return new AiDecisionTrace(
                objectiveKind: metadata?.ObjectiveKind ?? "Unknown",
                moduleName: bid?.Module?.GetType().Name ?? "Unknown",
                score: bid?.Utility ?? 0,
                target: DescribeTarget(metadata),
                reason: metadata?.Reason ?? "No strategic reason recorded.",
                armyIds: bid?.Armies?.Where(army => army != null).Select(army => army.Id).ToArray(),
                commandNames: commands?.Select(command => command.GetType().Name).ToArray(),
                outcome: outcome,
                blockingReason: blockingReason);
        }

        private static string ClassifyBlockingReason(IBid bid, int generatedBeforeSuppression, World world)
        {
            if (generatedBeforeSuppression > 0)
            {
                return BlockedReasonCategories.RepeatedCommandBatch;
            }

            if (bid?.Armies == null ||
                !bid.Armies.Any(army => army != null && !army.IsDead && army.Tile != null && army.MovesRemaining > 0))
            {
                return BlockedReasonCategories.NoSelectedAssets;
            }

            if (bid.Module is IBlockedReasonProvider provider &&
                !string.IsNullOrWhiteSpace(provider.LastBlockingReason))
            {
                return provider.LastBlockingReason;
            }

            var metadata = bid as IStrategicBidMetadata;
            if (IsTargetInvalidated(metadata, bid.Armies, world))
            {
                return BlockedReasonCategories.TargetInvalidated;
            }

            return BlockedReasonCategories.Unknown;
        }

        private static bool IsTargetInvalidated(
            IStrategicBidMetadata metadata,
            IReadOnlyCollection<Army> armies,
            World world)
        {
            if (metadata == null || world == null)
            {
                return false;
            }

            var actingClan = armies?
                .Where(army => army?.Clan != null)
                .Select(army => army.Clan)
                .FirstOrDefault();

            if (!string.IsNullOrWhiteSpace(metadata.TargetCityShortName))
            {
                var city = world.GetCities().FirstOrDefault(candidate =>
                    string.Equals(candidate.ShortName, metadata.TargetCityShortName, StringComparison.OrdinalIgnoreCase));
                return city == null || city.Tile == null || city.Clan == actingClan;
            }

            if (!string.IsNullOrWhiteSpace(metadata.TargetLocationShortName))
            {
                var location = world.GetLocations().FirstOrDefault(candidate =>
                    string.Equals(candidate.ShortName, metadata.TargetLocationShortName, StringComparison.OrdinalIgnoreCase));
                return location == null || location.Tile == null || location.Searched;
            }

            return false;
        }

        private static string DescribeTarget(IStrategicBidMetadata metadata)
        {
            if (metadata == null)
            {
                return "none";
            }

            if (!string.IsNullOrWhiteSpace(metadata.TargetCityShortName))
            {
                return "city:" + metadata.TargetCityShortName;
            }

            if (!string.IsNullOrWhiteSpace(metadata.TargetLocationShortName))
            {
                return "location:" + metadata.TargetLocationShortName;
            }

            return metadata.TargetX.HasValue && metadata.TargetY.HasValue
                ? "tile:" + metadata.TargetX.Value + "," + metadata.TargetY.Value
                : "none";
        }

        private void LogDecisionStart(World world)
        {
            if (!Log.InformationEnabled || logger == null)
            {
                return;
            }

            var player = Game.Current?.GetCurrentPlayer();
            var selected = Game.Current != null && Game.Current.ArmiesSelected()
                ? DescribeArmies(Game.Current.GetSelectedArmies())
                : "none";
            logger.LogInformation(
                $"[Adapta] Decision start player={DescribePlayer(player)} state={Game.Current?.GameState} world={world?.Name ?? "unknown"} selected={selected}.");
        }

        private void LogTurnModuleCommands(ITurnModule module, List<ICommandAction> commands)
        {
            if (!Log.InformationEnabled || logger == null)
            {
                return;
            }

            logger.LogInformation(
                $"[Adapta] Turn module {module.GetType().Name} generated {commands.Count} command(s): {DescribeCommands(commands)}.");
        }

        private void LogBids(string label, List<IBid> bids)
        {
            if (!Log.InformationEnabled || logger == null)
            {
                return;
            }

            logger.LogInformation($"[Adapta] {label} bids: count={bids.Count}.");
            foreach (var bid in bids
                .Where(bid => bid != null)
                .OrderByDescending(bid => bid.Utility)
                .ThenBy(bid => bid.Armies?.Where(army => army != null).Select(army => army.Id).DefaultIfEmpty(int.MaxValue).Min())
                .Take(12))
            {
                logger.LogInformation(
                    $"[Adapta] {label} bid module={bid.Module?.GetType().Name ?? "Unknown"} utility={bid.Utility:0.000} armies={DescribeArmies(bid.Armies)}.");
            }

            if (bids.Count > 12)
            {
                logger.LogInformation($"[Adapta] {label} bid log truncated after 12 of {bids.Count}.");
            }
        }

        private void LogAcceptedBids(List<IBid> acceptedBids, List<IBid> candidateBids)
        {
            if (!Log.InformationEnabled || logger == null)
            {
                return;
            }

            LogBids("Accepted", acceptedBids);
            var rejected = candidateBids.Count - acceptedBids.Count;
            if (rejected > 0)
            {
                logger.LogInformation($"[Adapta] Rejected bids due to lower utility or reserved armies: count={rejected}.");
            }
        }

        private void LogBidCommands(IBid bid, List<ICommandAction> commands)
        {
            if (!Log.InformationEnabled || logger == null)
            {
                return;
            }

            var moduleName = bid?.Module?.GetType().Name ?? "Unknown";
            if (commands.Count == 0)
            {
                logger.LogInformation(
                    $"[Adapta] Accepted bid produced no executable commands module={moduleName} utility={bid?.Utility ?? 0:0.000} armies={DescribeArmies(bid?.Armies)}.");
                return;
            }

            logger.LogInformation(
                $"[Adapta] Accepted bid generated {commands.Count} command(s) module={moduleName}: {DescribeCommands(commands)}.");
        }

        private void LogDecisionComplete(List<ICommandAction> commands)
        {
            if (!Log.InformationEnabled || logger == null)
            {
                return;
            }

            logger.LogInformation($"[Adapta] Decision complete generated={commands.Count} command(s): {DescribeCommands(commands)}.");
        }

        private List<ICommandAction> SuppressRepeatedCommandBatch(IBid bid, List<ICommandAction> commands)
        {
            if (commands == null || commands.Count == 0)
            {
                return commands ?? new List<ICommandAction>();
            }

            EnsureTurnContext();

            var signature = CreateCommandBatchSignature(bid, commands);
            commandSignatureCounts.TryGetValue(signature, out var count);
            count++;
            commandSignatureCounts[signature] = count;

            if (count < RepeatedCommandSignatureLimit)
            {
                return commands;
            }

            logger?.LogWarning(
                $"[Adapta] Suppressing repeated command batch after {count} identical attempt(s): {signature}.");
            return new List<ICommandAction>();
        }

        // A long rally can stop one step short of expensive terrain. With the
        // last point a fresh search may see only a distant group behind us.
        // Keep the traveled path for this turn only, never a cross-turn order.
        private readonly Dictionary<string, Tile[]> rallyPaths = new Dictionary<string, Tile[]>();

        private readonly Dictionary<string, Tile[]> searchPaths = new Dictionary<string, Tile[]>();

        private bool ReversesSearchWithoutJoining(MoveOnceCommand next)
        {
            if (next.Path == null || next.Path.Count <= 2 ||
                !searchPaths.TryGetValue(DescribeArmyIds(next.Armies), out var previous))
                return false;

            var current = next.Armies[0].Tile;
            var index = Array.IndexOf(previous, current);
            return index > 0 && index + 1 < previous.Length &&
                next.Path[0] == current && next.Path[1] == previous[index - 1] &&
                !Game.Current.MovementCoordinator.HasSufficientMovesPath(
                    next.Armies, next.Path.ToList(), next.Path[next.Path.Count - 1]);
        }

        private bool RetracesRally(MoveOnceCommand next)
        {
            if (next.Path == null || next.Path.Count <= 2 ||
                !rallyPaths.TryGetValue(DescribeArmyIds(next.Armies), out var previous))
                return false;

            var current = next.Armies[0].Tile;
            var index = Array.IndexOf(previous, current);
            if (index <= 0 || index + 1 >= previous.Length ||
                next.Path[0] != current || next.Path[1] != previous[index - 1])
                return false;

            var receiver = previous[previous.Length - 1];
            var player = next.Armies[0].Player;
            if (!receiver.GetAllArmies().Any(a => !a.IsDead && a.Player == player))
                return false;
            for (var i = index + 1; i < previous.Length; i++)
            {
                if (!previous[i].HasRoom(next.Armies.Count) || !previous[i].CanTraverseHere(next.Armies))
                    return false;
            }
            // A new rendezvous that can actually finish this turn is useful.
            return !Game.Current.MovementCoordinator.HasSufficientMovesPath(
                next.Armies, next.Path.ToList(), next.Path[next.Path.Count - 1]);
        }

        private void EnsureTurnContext()
        {
            var turnContext = CreateTurnContextKey();
            if (ReferenceEquals(commandSignatureGame, Game.Current) &&
                string.Equals(commandSignatureTurnContext, turnContext, StringComparison.Ordinal))
            {
                return;
            }

            commandSignatureCounts.Clear();
            blockedBidCounts.Clear();
            captureDepartures.Clear();
            rallyPaths.Clear();
            searchPaths.Clear();
            waitedForAssembly.Clear();
            commandSignatureGame = Game.Current;
            commandSignatureTurnContext = turnContext;
        }

        private static bool TurnsAwayFromCapture(List<ICommandAction> commands, Dictionary<int, CaptureModule.PendingApproach> targets)
        {
            // Keep attacks and other actions. Only reconsider a pure travel fallback.
            if (commands.Any(c => !(c is MoveOnceCommand || c is SelectArmyCommand || c is DeselectArmyCommand)))
                return false;

            foreach (var move in commands.OfType<MoveOnceCommand>())
            {
                if (move.Path == null || move.Path.Count < 2) continue;
                var next = move.Path[1];
                foreach (var army in move.Armies)
                {
                    if (!targets.TryGetValue(army.Id, out var pending)) continue;
                    var target = pending.Step;
                    var from = army.Tile;
                    // Compare actual first steps. A city route may initially lead away from the city.
                    var alignment = (next.X - from.X) * (target.X - from.X) +
                                    (next.Y - from.Y) * (target.Y - from.Y);
                    if (alignment < 0) return true;
                }
            }
            return false;
        }

        private int GetBlockedBidCount(IBid bid)
        {
            var key = CreateBidRecoveryKey(bid);
            if (key == null)
            {
                return 0;
            }

            return blockedBidCounts.TryGetValue(key, out var count) ? count : 0;
        }

        private void UpdateBlockedBidMemory(IBid bid, AiDecisionTrace trace)
        {
            var key = CreateBidRecoveryKey(bid);
            if (key == null || trace == null)
            {
                return;
            }

            if (string.Equals(trace.Outcome, "blocked", StringComparison.OrdinalIgnoreCase))
            {
                blockedBidCounts.TryGetValue(key, out var count);
                blockedBidCounts[key] = count + 1;
                return;
            }

            if (string.Equals(trace.Outcome, "executed", StringComparison.OrdinalIgnoreCase))
            {
                blockedBidCounts.Remove(key);
            }
        }

        private static string CreateBidRecoveryKey(IBid bid)
        {
            if (bid == null)
            {
                return null;
            }

            var metadata = bid as IStrategicBidMetadata;
            return string.Join(
                ";",
                bid.Module?.GetType().Name ?? "Unknown",
                metadata?.ObjectiveKind ?? "Unknown",
                metadata?.TargetCityShortName ?? string.Empty,
                metadata?.TargetLocationShortName ?? string.Empty,
                metadata?.TargetX?.ToString() ?? string.Empty,
                metadata?.TargetY?.ToString() ?? string.Empty,
                DescribeArmyIds(bid.Armies));
        }

        private static string CreateTurnContextKey()
        {
            var player = Game.Current?.GetCurrentPlayer();
            return player == null
                ? "none"
                : $"{player.Clan?.ShortName ?? player.GetDisplayName()}:{player.Turn}";
        }

        private static string CreateCommandBatchSignature(IBid bid, IReadOnlyList<ICommandAction> commands)
        {
            var metadata = bid as IStrategicBidMetadata;
            var armies = DescribeArmyStateForSignature(bid?.Armies);
            var commandBatch = string.Join("|", commands.Select(DescribeCommandForSignature));
            return string.Join(
                ";",
                bid?.Module?.GetType().Name ?? "Unknown",
                metadata?.ObjectiveKind ?? "Unknown",
                metadata?.TargetCityShortName ?? string.Empty,
                metadata?.TargetLocationShortName ?? string.Empty,
                metadata?.TargetX?.ToString() ?? string.Empty,
                metadata?.TargetY?.ToString() ?? string.Empty,
                armies,
                commandBatch);
        }

        private static string DescribeCommandForSignature(ICommandAction command)
        {
            switch (command)
            {
                case MoveOnceCommand move:
                    return $"{nameof(MoveOnceCommand)}:{DescribeArmyIds(move.Armies)}->{move.X},{move.Y}";
                case AttackOnceCommand attack:
                    return $"{nameof(AttackOnceCommand)}:{DescribeArmyIds(attack.Armies)}->{attack.X},{attack.Y}";
                case ArmyCommand armyCommand:
                    return $"{command.GetType().Name}:{DescribeArmyIds(armyCommand.Armies)}";
                default:
                    return command?.GetType().Name ?? "null";
            }
        }

        private static string DescribeArmyStateForSignature(IReadOnlyCollection<Army> armies)
        {
            if (armies == null || armies.Count == 0)
            {
                return "none";
            }

            return string.Join(
                ",",
                armies
                    .Where(army => army != null)
                    .OrderBy(army => army.Id)
                    .Select(army => $"{army.Id}@{DescribeTile(army.Tile)}:{army.MovesRemaining}"));
        }

        private static string DescribeArmyIds(IReadOnlyCollection<Army> armies)
        {
            if (armies == null || armies.Count == 0)
            {
                return "none";
            }

            return string.Join(",", armies.Where(army => army != null).OrderBy(army => army.Id).Select(army => army.Id));
        }

        private static bool HasReservedArmy(IBid bid, HashSet<int> reservedArmyIds)
        {
            return bid?.Armies != null &&
                   bid.Armies.Any(army => army != null && reservedArmyIds.Contains(army.Id));
        }

        private static void ReserveArmies(IBid bid, HashSet<int> reservedArmyIds)
        {
            if (bid?.Armies == null)
            {
                return;
            }

            foreach (var army in bid.Armies.Where(army => army != null))
            {
                reservedArmyIds.Add(army.Id);
            }
        }

        private static string DescribePlayer(Player player)
        {
            return player == null
                ? "none"
                : $"{player.GetDisplayName()} turn={player.Turn} human={player.IsHuman} dead={player.IsDead}";
        }

        private static string DescribeArmies(IReadOnlyCollection<Army> armies)
        {
            if (armies == null || armies.Count == 0)
            {
                return "none";
            }

            var descriptions = armies
                .Where(army => army != null)
                .Take(4)
                .Select(army =>
                    $"{army}(id={army.Id},tile={DescribeTile(army.Tile)},moves={army.MovesRemaining},defending={army.IsDefending})")
                .ToList();

            if (armies.Count > descriptions.Count)
            {
                descriptions.Add($"+{armies.Count - descriptions.Count} more");
            }

            return string.Join("; ", descriptions);
        }

        private static string DescribeCommands(IReadOnlyCollection<ICommandAction> commands)
        {
            if (commands == null || commands.Count == 0)
            {
                return "none";
            }

            return string.Join(", ", commands.Select(command => command.GetType().Name));
        }

        private static string DescribeTile(Tile tile)
        {
            return tile == null ? "none" : $"({tile.X},{tile.Y})";
        }
    }
}
