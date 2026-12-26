// SPDX-License-Identifier: MIT
// The server world's part: looting for every player. Runs only where a server world runs (Kiln.Client.IsDedicatedServer ||
// Kiln.Client.IsHosting), between ServerStartedEvent and ServerStoppingEvent, once per hosted world; every per-world and
// per-player state is dropped at the stop. This file is the Kiln glue (lifecycle, config, channel, events, ticks,
// diagnostics); the rules are in LootLoop, the Kiln calls of the loop in KilnGame.
using Kiln;
using KilnAutoLoot.Core;
using KilnAutoLoot.Net;

namespace KilnAutoLoot.Server;

internal sealed class LootServer
{
    private const string StatusId = "kiln-auto-loot.server";
    private const long CounterLineMs = 5000;   // the debug counter line every 5 s

    public LootServer(Data data)
    {
        Data = data;
        _altars = new AltarZones();
        _smash = new Smash(data, new KilnSmashWorld(_altars));
        _hold = new PickupHold(ReevaluatePickup, _altars.Contains);
    }

    public Data Data { get; }

    /// <summary>The server settings (kiln-auto-loot-server.json), registered at the first ServerStartedEvent and kept
    /// for the whole process (a config cannot be registered twice); null outside a running server world. In a hosted game
    /// the window edits it on the server thread and calls Save; the change comes back through Changed.</summary>
    public ModConfig<ServerSettings>? ServerConfig => _running ? _config : null;

    /// <summary>The server settings while this player's game runs no world (the main menu): the window edits the file
    /// there, and the next world this game hosts starts with it. A player asked to set the stack size before loading a
    /// save, not only inside it. Null in a world, and until <see cref="EnsureMenuConfig"/> registered the
    /// file.</summary>
    public ModConfig<ServerSettings>? MenuConfig => !_running && !Kiln.Client.InGame ? _config : null;

    /// <summary>`enabled` as the running world started with it (the value in effect until the next world); null outside a
    /// running server world. Any thread.</summary>
    public bool? EnabledInWorld => _running ? _enabled : null;

    /// <summary>A notice for the hosting game's own player (never sent over the network). Tick thread.</summary>
    public event Action<EntityId, NoticeMsg>? LocalNotice;

    /// <summary>What the server applies for the hosting game's own player. Tick thread.</summary>
    public event Action<ServerInfoMsg>? LocalServerInfo;

    /// <summary>The salvage state for the hosting game's own player. Tick thread.</summary>
    public event Action<SalvageStateMsg>? LocalSalvageState;

    private SalvageServer? _salvage;

    private readonly TickClock _clock = new();
    private readonly AltarZones _altars;
    private readonly Smash _smash;
    private readonly PickupHold _hold;                            // 0.2.25: "Trees with skipped items: Cut down"
    private readonly PullHold _pulls = new();                      // 0.2.30: and what it holds is not pulled either
    private readonly PullHold.IWorld _pullWorld = new KilnPullWorld();
    private IDisposable? _pullBinding;                              // the program, bound for one world
    private Func<EntityId, uint?>? _pullItemOf;                     // the loop's HandPickupItem, made once per world
    private bool _pullFaultSaid;
    private bool _pullQuerySaid;                                     // 0.2.31: a failed scan, said once per world
    private long _nextPullErrorLog;
    private BlastMining? _blast;                                    // 0.2.27: bombs and explosive arrows mine
    private readonly List<uint> _blastPlayers = [];                // SyncBlastPlayers' list (kept to spare one a step)
    private Action<BlastShot, string?, IReadOnlyDictionary<byte, long>, IReadOnlyList<(uint Item, int Count)>>? _blastLine;
    private Action<SmashTarget, SmashKind, SmashSwitches>? _smashHitLine;
    private Action<EntityId, Guid?, string>? _smashLeftLine;
    private EntityId _smashPlayer;
    private readonly List<EventSubscription> _subscriptions = [];
    private readonly HashSet<EntityId> _badJsonLogged = [];
    private readonly HashSet<EntityId> _sendInfoWarned = [];
    private ModConfig<ServerSettings>? _config;
    private ModContext? _context;
    private LootLoop? _loop;
    internal Client.SightRayOverlay? SightRays { get; set; }
    private DiagLog? _diag;
    private bool _started, _looting, _subscribedConfig;
    private volatile bool _running, _enabled;   // read by the window (EnabledInWorld)

    /// <summary>The capabilities the loop cannot work without. Items, combat and line of sight are
    /// optional: KilnGame falls back when they are off.</summary>
    private static readonly string[] Needed = ["kiln.players", "world.find", "kiln.spawn", "gameplay.emit", "gameplay.intercept"];

    private static string? MissingCapability()
    {
        foreach (var c in Needed)
            if (!Capabilities.Is(c)) return $"{c} is not available ({Capabilities.Why(c)})";
        return null;
    }
    private long _nextCounterLine, _lastCountedScans = -1, _nextErrorLog;
    private (EntityId Player, PersonalSettings Settings)? _hostPersonal;
    private ServerLimits? _limitsFor;   // the limits _limitsJson was written for
    private string? _limitsJson;
    private (EntityId Player, bool Open)? _hostWindow;

    private CommandRegistration? _command;   // "/autoloot near"
    private string? _receivedError;   // why the items-received subscription failed (null: subscribed, or no such event)
    private string? _spawnError;      // why the spawn subscription failed (null: subscribed)
    private string? _pickupError = "not subscribed yet";   // why the walk-over pickup subscription failed (null: subscribed)
    private bool? _holdWorksSaid;     // what kiln.log last said about keeping walk-over pickups on the ground (null: nothing yet)
    private long _nextHeldLine, _heldAtLine;
    private const long HeldLineMs = 60_000;   // the "pickup: ... stays on the ground" line at most once a minute

    private static bool IsServerWorld => Kiln.Client.IsDedicatedServer || Kiln.Client.IsHosting;

    private Logger? Log => _context?.Log;

    /// <summary>From OnLoad (tick thread): subscribes; the world part starts at ServerStartedEvent.</summary>
    public void Start()
    {
        if (_started) return;
        _started = true;
        _context = AutoLootMod.ModContext;
        _subscriptions.Add(Events.On<ServerStartedEvent>(e => StartWorld($"ServerStarted ({e.Source})")));
        _subscriptions.Add(Events.On<ServerStoppingEvent>(e => StopWorld($"ServerStopping ({e.Reason})")));
        _subscriptions.Add(Events.On<LootEvent>(OnLoot));
        _subscriptions.Add(Events.On<LootEvent>(OnLootGuard, EventPriority.Lowest));
        _subscriptions.Add(Events.On<ItemPickupEvent>(OnItemPickup));
        _subscriptions.Add(Events.On<ItemTossEvent>(e => Salvage(s => s.Tossed(e))));
        // loose items mods spawn through Kiln: a ground pickup from one is never ground loot; followed only with automatic
        // salvage on (off in 0.2.21: the rules only mark, and nothing is subscribed)
        _spawnError = AutoSalvage.On ? null : "automatic salvage is off";
        if (AutoSalvage.On)
        {
            try { _subscriptions.Add(Events.On<EntitySpawnedEvent>(e => Salvage(s => s.Spawned(e.Entity)))); }
            catch (Exception e) { _spawnError = e.Message; }
        }
        // a player opening a chest's screen: gear taken out of world loot by hand comes with no pickup note
        _subscriptions.Add(Events.On<InteractEvent>(e =>
        {
            if (_enabled && e.ByPlayer && !e.Canceled && !e.Injected) Salvage(s => s.Opened(e.Guest, e.Host));
        }));
        // walk-over pickups: the salvage rules follow them, and "Trees with skipped items: Cut down" refuses what a
        // player's filter leaves (0.2.25, PickupHold)
        try
        {
            _subscriptions.Add(Events.On<ItemPickingUpEvent>(OnPickingUp));
            _pickupError = null;
        }
        catch (Exception e)
        {
            _pickupError = e.Message;
            Log?.Info($"Kiln Auto Loot: no walk-over pickup events ({e.Message}); salvage rules see loot interactions only, and " +
                      "\"Trees with skipped items: Cut down\" leaves those trees standing");
        }
        // Kiln 0.2.0-dev.32.11's items received, bound by reflection (written for an older SDK): ground pickups for the
        // salvage rules; kiln.log says at each world's start whether it runs
        _receivedError = null;
        if (ReceivedEvents.Installed)
        {
            try { _subscriptions.Add(ReceivedEvents.On(r => { if (_enabled) Salvage(s => s.Received(r)); })); }
            catch (Exception e) { _receivedError = e.Message; }
        }
        AutoLootMod.Hub.SalvageCmdReceived += OnSalvageCmd;
        AutoLootMod.Hub.PersonalReceived += OnPersonal;
        AutoLootMod.Hub.ClientStateReceived += OnClientState;
        AutoLootMod.Hub.CommandReceived += OnCommand;
        if (_context is not null) { _context.Tick.Pre += OnTick; _context.Tick.Post += OnBlastPost; }
        if (IsServerWorld && Lifecycle.IsServerRunning) StartWorld("loaded while the server runs");
    }

    public void Stop()
    {
        if (!_started) return;
        _hold.ReleaseAll();   // the world and other mods' pickup listeners can outlive this mod
        ReleasePulls();       // and the pickups kept from their pull: other players' auto-collect takes them again
        StopWorld("the mod unloads");
        foreach (var s in _subscriptions) s.Dispose();
        _subscriptions.Clear();

        AutoLootMod.Hub.PersonalReceived -= OnPersonal;
        AutoLootMod.Hub.ClientStateReceived -= OnClientState;
        AutoLootMod.Hub.CommandReceived -= OnCommand;
        AutoLootMod.Hub.SalvageCmdReceived -= OnSalvageCmd;
        if (_context is not null) { _context.Tick.Pre -= OnTick; _context.Tick.Post -= OnBlastPost; }
        _diag?.Dispose();
        _diag = null;
        _started = false;
    }

    /// <summary>The local player's settings, from the client part in a hosted game (same process). Tick thread. No skip
    /// ids: the server part reads the same Data as the hosting game, whose item table has the game's English and German
    /// names, so the skip list matches here as it does in the window.</summary>
    public void SetLocalPersonal(EntityId player, PersonalSettings settings)
    {
        _hostPersonal = (player, settings.Clone());
        if (_loop is null) return;   // applied when the world starts
        _loop.SetPersonal(player, settings.Clone());
        SettingsLine(player, "host");
        SendInfo(player);
    }

    /// <summary>The host's own command (the gather focus key), from the client part in the same process. Tick thread.
    /// Answers with LocalServerInfo.</summary>
    public void SetLocalCommand(EntityId player, Net.CommandKind kind) => RunCommand(player, kind);

    /// <summary>The host's own salvage command, from the client part in the same process. Tick thread.</summary>
    public void SetLocalSalvage(EntityId player, SalvageCmd kind, ulong[] tokens)
    {
        if (_salvage is null) LocalSalvageState?.Invoke(NoSalvage);
        else Salvage(s => s.Command(player, kind, tokens));
    }

    /// <summary>The answer while this world has no salvage (the mod off, looting off for a missing service).</summary>
    private static readonly SalvageStateMsg NoSalvage = new(SalvageReady.Off, 0, 0, [], default, false);

    private void OnSalvageCmd(SalvageCmdMsg m, EntityId player)
    {
        if (!_running) return;
        if (_salvage is null) AutoLootMod.Hub.SendTo(player, NoSalvage);
        else Salvage(s => s.Command(player, m.Kind, m.Tokens));
    }

    /// <summary>Runs salvage work; a failure is logged at most once a minute and never faults the tick.</summary>
    private void Salvage(Action<SalvageServer> work)
    {
        if (_salvage is not { } s) return;
        try { work(s); }
        catch (Exception e)
        {
            if (_clock.NowMs >= _nextSalvageError)
            {
                _nextSalvageError = _clock.NowMs + 60_000;
                Log?.Error(e, "Kiln Auto Loot: salvage failed this step");
            }
        }
    }

    private long _nextSalvageError;

    private void SendSalvage(EntityId player, SalvageStateMsg m)
    {
        if (IsHostPlayer(player)) LocalSalvageState?.Invoke(m);
        else if (ChannelHub.HasMod(player)) AutoLootMod.Hub.SendTo(player, m);
    }

    /// <summary>The local player's window state, from the client part in a hosted game. Tick thread.</summary>
    public void SetLocalWindowOpen(EntityId player, bool open)
    {
        _hostWindow = (player, open);
        _loop?.SetWindowOpen(player, open);
    }

    // ---------------------------------------------------------------- world lifecycle

    /// <summary>The window opened outside a world in a player's game: registers the server settings so the window can
    /// edit them (once per process; a world start registers them otherwise). Tick thread.</summary>
    public void EnsureMenuConfig()
    {
        if (!Kiln.Client.IsDedicatedServer && !Kiln.Client.InGame) RegisterConfig();
    }

    private ModConfig<ServerSettings> RegisterConfig()
    {
        if (_config is null)
        {
            // the defaults for players without the mod: keys added since the file was written start from the old ones
            var carry = ConfigCarryOver.Before(AutoLootMod.Id + "-server", "defaults");
            _config = Config.Register<ServerSettings>(ConfigKind.Server);
            ConfigCarryOver.After(_config, carry, line => AutoLootMod.ModContext?.Log.Info(line));
        }
        if (!_subscribedConfig)
        {
            _config.Changed += OnConfigChanged;   // ignored while no world runs
            _subscribedConfig = true;
        }
        return _config;
    }

    private void StartWorld(string why)
    {
        if (_running || !IsServerWorld) return;
        var s = RegisterConfig().Value;
        _enabled = s.Enabled;   // the file's value now; kept for this world, a change applies to the next one
        _running = true;
        // "/autoloot near": what every entity in the player's reach is, and what the next scan decides for it (0.2.8);
        // only where a world runs (a dedicated server, a hosting game)
        try { _command ??= Commands.Register("autoloot", NearCommand, CommandPermission.Everyone, usage: "near",
            description: "Kiln Auto Loot: what is around you and what Auto Loot does with each (also in kiln.log)"); }
        catch (Exception e) when (e is KilnUnavailableException or InvalidOperationException or ArgumentException)
        {
            Log?.Info($"Kiln Auto Loot: no /autoloot command ({e.Message})");
        }
        _clock.Advance(0);
        if (_context is not null) _diag ??= new DiagLog(Path.Combine(_context.DataDirectory, "kiln-auto-loot.log"));
        var game = new KilnGame(KeyLine, _altars) { SightRays = SightRays };
        _loop = new LootLoop(game, _clock, Data, SendNotice, KeyLine) { CounterLine = text => _diag?.Write(text) };
        _loop.Configure(s);
        _nextCounterLine = _clock.NowMs + CounterLineMs;
        _lastCountedScans = -1;

        var d = _loop.SettingsOf(default);
        KeyLine($"Kiln Auto Loot {AutoLootMod.Version}: world up ({why}); enabled={s.Enabled} " +
                $"maxStack={s.MaxStack} backpackCheat={s.BackpackCheat} counterLog={s.CounterLog} maxRadius={s.Limits.MaxRadius}");
        KeyLine($"defaults for players without the mod: radius={d.Radius:0.0} looting={B(d.Looting)} corpsesOnly={B(d.CorpsesOnly)} corpses={B(d.Corpses)} " +
                $"takeInPlace={B(d.TakeInPlace)} visibleOnly={B(d.VisibleOnly)}");
        KeyLine($"data: {Data.Templates.Count} templates, {Data.Items.All.Count} items, {Data.Quest.Count} quest items");
        ProbeTrace.WorldUp(this, _loop, Data, _context);   // the probe build only
        if (!_enabled)
        {
            KeyLine("enabled=false in kiln-auto-loot-server.json: this world gets no looting, smashing or data changes");
            return;
        }
        WorldData.Apply(s);
        _smash.Start();
        _smash.Notice = (player, notice) => SendNotice(player, NoticeMsg.ForSmash(notice));   // 0.2.17, any counterLog
        _smash.FirstUnknown = reason => KeyLine(SmashUnknownLine(reason));   // 0.2.22, once per world
        _looting = MissingCapability() is null;
        if (!_looting)
        {
            // fail safe: a needed service is off: nothing automatic, the game keeps running
            KeyLine($"looting is off in this world: {MissingCapability()}");
            return;
        }
        KeyLine(PickupMoves.Line(game.PickupMovesAvailable));   // 0.2.21: whether pickup handlers see the slot moves
        if (game.SightAvailable) KeyLine(DoorSight.Line(DoorSight.Installed, DoorSight.Available));   // 0.2.22: doors
        SightRays?.SetHosted(true);
#pragma warning disable KILN121 // kiln.players is in Needed, checked above
        Kiln.Players.Joined += OnJoined;
        Kiln.Players.Left += OnLeft;
        foreach (var p in Kiln.Players.All) _loop.Join(p.Entity);
#pragma warning restore KILN121
        if (_hostPersonal is { } lp) _loop.SetPersonal(lp.Player, lp.Settings.Clone());
        if (_hostWindow is { } lw) _loop.SetWindowOpen(lw.Player, lw.Open);
        var loop = _loop;
        _salvage = new SalvageServer(Data, _clock, p => loop.SettingsOf(p), () => _config?.Value.Limits, SendSalvage, KeyLine);
        Salvage(s => s.StartWorld());
        var received = ReceivedEvents.Installed && _receivedError is null && ReceivedEvents.Available;
        KeyLine(ReceivedEvents.Line(ReceivedEvents.Installed, received, _receivedError));   // 0.2.21: ground pickups
        Salvage(s => s.ReceivedEventsOn = received);
        Salvage(s => s.SpawnsFollowed = _spawnError is null);
        KeyLine(SalvageAutoRules.Line(AutoSalvage.On));                                 // 0.2.21: the rules only mark
        KeyLine(CheckedTakes.Line(CheckedTakes.Installed, CheckedTakes.Available));   // 0.2.21: how salvage takes gear
        loop.Moved = move => Salvage(s => s.MovedIn(move));
        _blast ??= new BlastMining(KeyLine);
        KeyLine(_blast.Start());   // 0.2.27: the game's blast programs watched, or why not
        KeyLine(StartPulls(loop));   // 0.2.30: held drops kept from their pull, or why not
        loop.SalvageMark = () => _salvage?.HistoryMark;
        foreach (var p in _loop.Players.Keys) SendInfo(p);
        try { StatusLines.Add(Status, StatusId); }
        catch (Exception e) { Log?.Warn($"Kiln Auto Loot: no status line ({e.Message})"); }
    }

    private void StopWorld(string why)
    {
        if (!_running) return;
        _running = false;
        SightRays?.SetHosted(false);
        _command?.Dispose();
        _command = null;
        if (_looting)
        {
#pragma warning disable KILN121 // subscribed only when kiln.players was on
            Kiln.Players.Joined -= OnJoined;
            Kiln.Players.Left -= OnLeft;
#pragma warning restore KILN121
        }
        _looting = false;
        _hold.Clear();
        StopPulls();
        _blast?.Stop();
        _holdWorksSaid = null;
        _nextHeldLine = _heldAtLine = 0;
        if (_enabled)
        {
            _smash.Stop();
            WorldData.Reset();
        }
        try { StatusLines.Remove(StatusId); }
        catch (Exception) { }
        _salvage?.StopWorld();
        _salvage = null;
        ProbeTrace.WorldDown();   // the probe build only
        if (_loop is not null) KeyLine($"world stops ({why}): {_loop.Counters.Summary()}");
        _loop?.Reset();
        _loop = null;
        _limitsFor = null;
        _badJsonLogged.Clear();
        _sendInfoWarned.Clear();
    }

    private void OnConfigChanged(ConfigChangedEvent e)
    {
        if (!_running || _loop is null || _config is null) return;
        var s = _config.Value;
        _limitsFor = null;   // the limits may have changed in place: write their JSON again
        if (s.Enabled != _enabled) KeyLine($"enabled={s.Enabled}: takes effect when the world starts again");
        if (!_enabled) return;
        WorldData.Apply(s);
        _loop.Configure(s);
        foreach (var p in _loop.Players.Keys) SendInfo(p);
    }

    // ---------------------------------------------------------------- players and messages

    private void OnJoined(Player p)
    {
        if (!_running || !_looting || _loop is null) return;
        _loop.Join(p.Entity);
        if (IsHostPlayer(p.Entity))
        {
            if (_hostPersonal is { } lp && lp.Player == p.Entity) _loop.SetPersonal(lp.Player, lp.Settings.Clone());
            SendInfo(p.Entity);
        }
    }

    private void OnLeft(Player p)
    {
        _badJsonLogged.Remove(p.Entity);
        _sendInfoWarned.Remove(p.Entity);
        _hold.Left(p.Entity);
        _blast?.Left(p.Entity);
        Salvage(s => s.Left(p.Entity));
        if (_loop is null) return;
        _loop.Leave(p.Entity);
        if (_enabled) _smash.PlayerGone(p.Entity);
    }

    /// <summary>Only kept here: the tick applies the latest one per player (ApplySettings), so a flood of messages costs
    /// one application per player per half second.</summary>
    private void OnPersonal(PersonalMsg m, EntityId player)
    {
        if (!_running || _loop is null) return;
        // the ids come from the player's own item names (English and German); this server may know internal names only
        _loop.QueuePersonal(player, m.Json, m.SkipIds, m.OnlyIds);
    }

    /// <summary>A player's command (the gather focus key). Tick thread.</summary>
    private void OnCommand(CommandMsg m, EntityId player) => RunCommand(player, m.Kind);

    /// <summary>Every command is answered with the player's ServerInfoMsg (FocusItem = the focus after it), also when
    /// nothing changed, so the window always shows the server's state.</summary>
    private void RunCommand(EntityId player, CommandKind kind)
    {
        if (!_running || _loop is null) return;
        if (_loop.Command(player, kind, apply: _enabled && _looting).Reply) SendInfo(player);
    }

    private void ApplySettings()
    {
        if (_loop is null) return;
        foreach (var (player, read) in _loop.ApplyQueuedSettings())
        {
            if (!read && _badJsonLogged.Add(player))
                Log?.Warn($"Kiln Auto Loot: player {player} sent settings that do not read; keeping the previous ones");
            SettingsLine(player, "sent");
            SendInfo(player);
        }
    }

    private void OnClientState(ClientStateMsg m, EntityId player) => _loop?.SetWindowOpen(player, m.WindowOpen);

    private static bool IsHostPlayer(EntityId player) => Kiln.Client.IsHosting && Kiln.Client.HasLocalPlayer && Kiln.Client.LocalPlayer == player;

    private void SendNotice(EntityId player, NoticeMsg m)
    {
        if (IsHostPlayer(player)) LocalNotice?.Invoke(player, m);
        else if (ChannelHub.HasMod(player)) AutoLootMod.Hub.SendTo(player, m);
    }

    private void SendInfo(EntityId player)
    {
        if (_loop is null || _config is null) return;
        var s = _config.Value;
        if (!ReferenceEquals(_limitsFor, s.Limits))
        {
            _limitsFor = s.Limits;
            _limitsJson = SettingsJson.WriteLimits(s.Limits);
        }
        var msg = new ServerInfoMsg(_loop.EffectiveJsonOf(player), _limitsJson!,
            s.MaxStack, s.BackpackCheat, Kiln.Client.IsHosting, _enabled, LineOfSight: _loop.SightAvailable,
            FocusItem: _loop.FocusOf(player));
        if (IsHostPlayer(player)) LocalServerInfo?.Invoke(msg);
        else if (!ChannelHub.HasMod(player)) return;
        else if (AutoLootMod.Hub.SendTo(player, msg)) _sendInfoWarned.Remove(player);
        else if (_sendInfoWarned.Add(player))
            Log?.Warn($"Kiln Auto Loot: could not send settings reply to player {player}; waiting for the client to ask again");
    }

    // ---------------------------------------------------------------- tick, takes by hand, smash, diagnostics

    private void OnBlastPost(in TickInfo tick)
    {
        if (!_running) return;
        try { _blast?.AfterStep(); }
        catch (Exception e) { Log?.Error(e, "Kiln Auto Loot: blast observation read failed; vanilla digging is unchanged"); }
    }

    private void OnTick(in TickInfo tick)
    {
        _clock.Advance(tick.WallDeltaMs);
        if (!_running || _loop is null) return;
        ProbeTrace.Tick();   // the probe build only
        try { ApplySettings(); }   // also in a world with the mod off: the players' windows get the answer
        catch (Exception e)
        {
            if (_clock.NowMs >= _nextErrorLog)
            {
                _nextErrorLog = _clock.NowMs + 60_000;
                Log?.Error(e, "Kiln Auto Loot: applying a player's settings failed");
            }
        }
        try { SyncBlastPlayers(); }   // observe only: count last step, then read before the newly spawned vanilla digs
        catch (Exception e)
        {
            if (_clock.NowMs >= _nextErrorLog)
            {
                _nextErrorLog = _clock.NowMs + 60_000;
                Log?.Error(e, "Kiln Auto Loot: blast mining's step failed");
            }
        }
        if (!_enabled) return;
        try
        {
            using var _ = _altars.PinStep();
            SyncPickupHolds();   // setting/filter changes must release refusals even if looting or smashing faults
            if (_looting) PullStep();   // before the step: a pickup tagged in the last one is released in the next
            if (_looting) _loop.Step();
            var step = tick.Step;
            TickSalvage(step);
            SmashStep();
            CounterLine();
        }
        catch (Exception e)
        {
            // never let the loop fault the tick; say it at most once a minute
            if (_clock.NowMs >= _nextErrorLog)
            {
                _nextErrorLog = _clock.NowMs + 60_000;
                Log?.Error(e, "Kiln Auto Loot: the loot loop failed this step");
            }
        }
        finally
        {
            _loop.AdvanceGuardTick();
        }
    }

    /// <summary>The player's own LootEvent (E pressed or held): never canceled, whatever the player's switches say (a
    /// single press of E and the hold-E sweep look the same here, and what a player takes by hand is theirs to take).
    /// Noted for gather focus only. The game's own collection of a loose drop near the player (auto-collect loose loot,
    /// the area-loot key: PickupHold.GameCollects) is refused when the player has "Trees with skipped items: Cut down" in
    /// effect and their filter leaves the item (0.2.29), as a walk-over pickup is. Pre, tick thread.</summary>
    private void OnLoot(LootEvent e)
    {
        if (_hold.Any && !e.Canceled && PickupHold.GameCollects(e.Injected, e.ByPlayer, e.OfferId, e.BypassInteraction) &&
            HoldsCollected(_loop, _hold, e.Guest, e.Host, e.HostPosition))
        {
            e.Cancel();
            // 0.2.31: the game pulls this drop toward the player now; PullHold keeps it in place from the next step on
            if (_pullBinding is not null) _pulls.Refused(e.Host);
            if (_clock.NowMs >= _nextHeldLine) HeldLine();
            return;
        }
        LootRequested(e);
    }

    /// <summary>Last-word guard on surviving LootEvents: prevents double yields on plants and other
    /// DefaultInventory-without-Inventory targets when Auto Loot races a player's E press or another player's Auto
    /// Loot. Runs at EventPriority.Lowest so canceled events from other mods never consume the step slot. Pre, tick
    /// thread.</summary>
    private void OnLootGuard(LootEvent e)
    {
        if (!_running || !_enabled || !_looting || _loop is null || e.Canceled) return;
        _loop.GuardLoot(e);
    }

    // As for OnPickingUp: keep the salvage capture out of the handler so a refused take allocates no closure.
    private void LootRequested(LootEvent e)
    {
        if (!_running || !_enabled || !_looting || _loop is null || !e.ByPlayer || e.Canceled) return;
        Salvage(s => s.Looted(e.Guest, e.Host));   // the player's own and Auto Loot's: gear from it may meet a rule
        if (e.Injected) return;
        try
        {
            _loop.HandLoot(e.Guest, e.Host, e.LootAll);   // a single pickup by hand: confirmed when the item arrives
        }
        catch (Exception ex)
        {
            if (_clock.NowMs >= _nextErrorLog)
            {
                _nextErrorLog = _clock.NowMs + 60_000;
                Log?.Error(ex, "Kiln Auto Loot: noting a take by hand failed");
            }
        }
    }

    /// <summary>Whether PickupHold refuses the game's collection of <paramref name="drop"/> for <paramref name="player"/>:
    /// the drop's item as a take by hand reads it (its own, or its template's on the updated game). A read that fails or
    /// names no item lets the game take it, as before 0.2.29.</summary>
    internal static bool HoldsCollected(LootLoop? loop, PickupHold hold, EntityId player, EntityId drop, WorldPosition? at = null)
    {
        if (loop is null || !hold.Covers(player)) return false;
        try
        {
            if (loop.HandPickupItem(drop) is not { } item) return false;
            if (at is null && hold.MayAllowInBase(player, item)) at = loop.PositionOf(drop);
            return hold.Holds(player, item, at);
        }
        catch (Exception) { return false; }   // never fault the loot event
    }

    /// <summary>Items arrived in a player's inventory: confirms a pending hand take (gather focus). Tick thread.</summary>
    private void OnItemPickup(ItemPickupEvent e)
    {
        if (!_running || !_looting || _loop is null) return;
        _loop.ItemReceived(e.Receiver, e.ItemId, e.Source);
        if (_enabled) Salvage(s => s.Arrived(e.Receiver));
    }

    /// <summary>A walk-over pickup the game is about to make (kiln.decisions posts it in Pre, one or two steps after the
    /// game first tried; tick thread). Refused when the receiver has "Trees with skipped items: Cut down" in effect and
    /// their filter leaves the item (PickupHold, 0.2.25): it stays on the ground, and E still takes it (LootEvent, never
    /// refused here). Otherwise it goes to the salvage rules as before. With the choice in effect for nobody, nothing but
    /// the Any check runs before that.</summary>
    private void OnPickingUp(ItemPickingUpEvent e)
    {
        if (_hold.Any && !e.Canceled && HoldsPickingUp(_loop, _hold, e))
        {
            e.Cancel();
            if (_clock.NowMs >= _nextHeldLine) HeldLine();
            return;
        }
        PickupLooted(e);
    }

    private static bool HoldsPickingUp(LootLoop? loop, PickupHold hold, ItemPickingUpEvent e)
    {
        var at = e.Position;
        if (at is null && !e.GroundEntity.IsNone && hold.MayAllowInBase(e.Receiver, e.Item.Value))
        {
            try { at = loop?.PositionOf(e.GroundEntity); }
            catch (Exception) { }
        }
        return hold.Holds(e.Receiver, e.Item.Value, at);
    }

    // Keep the existing capture on the allowed path: C# otherwise allocates it even on a refused pickup's early return.
    private void PickupLooted(ItemPickingUpEvent e)
    {
        if (_salvage is not { } s) return;
        try { s.Looted(e.Receiver, e.GroundEntity); }
        catch (Exception ex) { Log?.Warn($"Kiln Auto Loot: salvage rules skipped one event: {ex.Message}"); }
    }

    private void TickSalvage(ulong step)
    {
        if (_salvage is not { } s) return;
        try { s.Tick(step); }
        catch (Exception ex) { Log?.Warn($"Kiln Auto Loot: salvage rules skipped one event: {ex.Message}"); }
    }

    /// <summary>kiln.log, at most once a minute while walk-over pickups are refused: the last one and how many since.</summary>
    private void HeldLine()
    {
        _nextHeldLine = _clock.NowMs + HeldLineMs;
        try
        {
            var (player, item, why) = _hold.Last;
            var name = Data.Items.TryGet(item, out var row) && (row.English.Length > 0 ? row.English : row.Internal) is { Length: > 0 } n
                ? n
                : item.ToString(System.Globalization.CultureInfo.InvariantCulture);
            KeyLine(PickupHold.Line(player, name, why, _hold.Held - _heldAtLine));
            _heldAtLine = _hold.Held;
        }
        catch (Exception) { }   // a log line never faults the pickup
    }

    private static bool _reevaluateFailSaid;

    /// <summary>Kiln's row for a cancelable walk-over pickup (docs/kiln/services/decisions.md).</summary>
    private const string PickupCapability = "events.pickup";

    /// <summary>PickupHold's callback: asks Kiln again about every walk-over pickup refused for the player (their choice
    /// went off, or their filter changed), so the game's next attempt follows the new rule instead of the remembered
    /// refusal. A failure is logged once per process; the hold then lasts until the player walks away and back.</summary>
    private static void ReevaluatePickup(EntityId player)
    {
        // Ok false (NoActiveExposure) only says nothing was held for them: nothing to do either way
        try { _ = Decisions.ReevaluatePickup(EntityId.None, player); }
        catch (Exception e)
        {
            if (_reevaluateFailSaid) return;
            _reevaluateFailSaid = true;
            KilnLog.Warn($"kiln-auto-loot: pickup: could not ask again about walk-over pickups kept on the ground (logged once): {e.Message}");
        }
    }

    /// <summary>Whether this server can keep walk-over pickups on the ground now (the subscription took, and Kiln's
    /// events.pickup is on: it may still be waiting for its hook early in a world). kiln.log says so at the first step of
    /// a world and whenever it changes.</summary>
    private bool HoldWorks()
    {
        var works = _pickupError is null && Capabilities.Is(PickupCapability);
        if (works != _holdWorksSaid)
        {
            _holdWorksSaid = works;
            KeyLine(PickupHold.WorksLine(works, works ? null : _pickupError ?? Capabilities.Why(PickupCapability)));
        }
        return works;
    }

    /// <summary>Sync every player's pickup rule before any failure-prone loot or smash work, so a failed game read or
    /// another player's failed smash cannot prevent a changed choice/filter from reopening remembered refusals.</summary>
    private void SyncPickupHolds()
    {
        if (_loop is null || _config is null) return;
        var limits = _config.Value.Limits;
        var holdWorks = HoldWorks();
        foreach (var (entity, state) in _loop.Players)
            _hold.Set(state, SmashRules.CutsSkippedTrees(state.Settings, limits, holdWorks) && _loop.Acts(entity));
    }

    /// <summary>A world's start, with looting on (tick thread): binds the mod's system program (kiln.programs.json) that
    /// adds AreaLootOverride to the pickups PullHold keeps from their pull, when kiln.world can run it and the game lays
    /// both area-loot components out as Kiln.Game's types say. Any failure leaves 0.2.29's behaviour: the game still pulls
    /// held drops, and their collection is still refused. The kiln.log line says which.</summary>
    private string StartPulls(LootLoop loop)
    {
        StopPulls();
        if (!Capabilities.Is("kiln.world") || !WorldConcurrent.IsAvailable)
            return PullHold.WorksLine(false, !Capabilities.Is("kiln.world") ? $"kiln.world: {Capabilities.Why("kiln.world")}"
                : $"world.ecs_read: {Capabilities.Why("world.ecs_read")}");
        string? why;
        try { why = Ecs.WhyNot<Ecs.AreaLoot>() ?? Ecs.WhyNot<Ecs.AreaLootOverride>(); }
        catch (Exception e) { why = e.Message; }
        if (why is not null) return PullHold.WorksLine(false, $"the game's area-loot components are not as Kiln knows them: {why}");
        try { _pullBinding = EcsPrograms.Bind(PullHold.ProgramKey, _pulls.Run); }
        catch (Exception e) { return PullHold.WorksLine(false, $"the mod's program is not bound: {e.Message}"); }
        _pullItemOf = loop.HandPickupItem;
        return PullHold.WorksLine(true, null);
    }

    /// <summary>A world's stop (tick thread): unbinds the program and forgets every kept pickup.</summary>
    private void StopPulls()
    {
        var binding = _pullBinding;
        _pullBinding = null;
        _pullItemOf = null;
        _pulls.Clear();
        _pullFaultSaid = false;
        _pullQuerySaid = false;
        try { binding?.Dispose(); }
        catch (Exception e) { Log?.Warn($"Kiln Auto Loot: unbinding the program that keeps held drops in place: {e.Message}"); }
    }

    /// <summary>The mod unloads in a running world: every override it set is cleared before the program goes.</summary>
    private void ReleasePulls()
    {
        if (!_running || _pullBinding is null) return;
        try { _pulls.ReleaseAll(_pullWorld); }
        catch (Exception e) { Log?.Warn($"Kiln Auto Loot: clearing the overrides on held drops at unload: {e.Message}"); }
    }

    /// <summary>Once per tick, after SyncPickupHolds and before the loot loop: PullHold's step. Never faults the tick; a
    /// failure is logged at most once a minute and the loop goes on.</summary>
    private void PullStep()
    {
        if (_pullBinding is null || _pullItemOf is null) return;
        try
        {
            try { _pulls.Step(_pullWorld, _hold, _pullItemOf, _clock.NowMs); }
            finally
            {
                // A failed hand-off or restore must not hide the scan's first failure (or the worker's fault).
                if (_pulls.Fault is { } fault && !_pullFaultSaid)
                {
                    _pullFaultSaid = true;
                    KeyLine(PullHold.WorksLine(false, fault));
                }
                if (_pulls.QueryError is { } why && !_pullQuerySaid)
                {
                    _pullQuerySaid = true;
                    KeyLine(PullHold.QueryLine(why));
                }
            }
        }
        catch (Exception e)
        {
            if (_clock.NowMs < _nextPullErrorLog) return;
            _nextPullErrorLog = _clock.NowMs + 60_000;
            Log?.Error(e, "Kiln Auto Loot: keeping held drops from their pull failed this step");
        }
    }

    /// <summary>Once per step: the players blast mining is in effect for (their switch and the server's, once their own
    /// settings or the world's defaults apply), then the observations queued by explosions since the last step (BlastMining).
    /// Before the loot loop; none of this can change or hold back a blast's dig.</summary>
    private void SyncBlastPlayers()
    {
        if (_blast is null) return;
        _blastPlayers.Clear();
        if (_enabled && _loop is not null && _config is not null && _looting)
        {
            var limits = _config.Value.Limits;
            foreach (var (entity, state) in _loop.Players)
                if (BlastRules.Mines(state.Settings, limits) && _loop.Acts(entity)) _blastPlayers.Add(entity.Value);
        }
        _blast.SetPlayers(_blastPlayers);
        _blast.Ran = _config is { } c && c.Value.CounterLog ? (_blastLine ??= BlastLine) : null;
        _blast.Step();   // always drain observations; the game does all digging regardless
    }

    /// <summary>counterLog: one line per observed blast: where, what it removed (cells per material) and what it gave.</summary>
    private void BlastLine(BlastShot b, string? why, IReadOnlyDictionary<byte, long> removed, IReadOnlyList<(uint Item, int Count)> given) =>
        _diag?.Write($"blast: player {b.Player} {b.TemplateName ?? $"0x{b.Template:x8}"} at {b.At.X:0.00},{b.At.Y:0.00},{b.At.Z:0.00} radius {b.Range:0.0} " +
                     $"damage {b.Damage}: " + (why is not null ? $"not counted ({why})" :
                         $"removed {(removed.Count == 0 ? "nothing" : string.Join(" ", removed.Select(kv => $"m{kv.Key}={kv.Value / 255.0:0.0}")))}; " +
                         $"gave {(given.Count == 0 ? "nothing" : string.Join(" ", given.Select(g => $"{g.Count}x{g.Item}")))}"));

    // SmashStep's players in this step, in turn order (kept to spare a list a step)
    private readonly List<(EntityId Entity, PlayerLoot State)> _smashOrder = [];

    /// <summary>A new Smash pass once per second per player (the smash rhythm); a pass that did not finish in its server
    /// step goes on in the next ones (Smash.Resume) until the next pass is due. All players' smashing shares one step's
    /// time and rays (Smash.BeginStep), and the players take turns going first.</summary>
    private void SmashStep()
    {
        if (_loop is null || _config is null) return;
        var now = _clock.NowMs;
        var limits = _config.Value.Limits;
        var lootBusy = _loop.LastStepMicros >= LootLoop.StepBudgetMicros / 2;
        _smashOrder.Clear();
        foreach (var (entity, state) in _loop.Players) _smashOrder.Add((entity, state));
        var first = _smash.BeginStep(_smashOrder.Count);
        for (var i = 0; i < _smashOrder.Count; i++)
        {
            var (entity, state) = _smashOrder[(first + i) % _smashOrder.Count];
            var pending = _smash.Pending(entity);
            var due = now >= state.NextSmashMs;
            if (!due && !pending) continue;
            // Do not pile Smash discovery onto a tick where LootLoop already used >= 2 ms; wait 1 tick for an idle step.
            if (!pending && lootBusy && now - state.NextSmashMs < 100) continue;
            if (!_loop.Acts(entity)) continue;   // nothing before their own settings
            if (due) state.NextSmashMs = now + 1000;
            if (Kiln.Players.Find(entity) is not { State: PlayerState.InGame, IsDead: false, Position: { } at })
            {
                _smash.PlayerLeft(entity);   // dead or not in the game: no unfinished pass carries on
                continue;
            }
            if (_config.Value.CounterLog)
            {
                _smashPlayer = entity;
                _smash.Hit = _smashHitLine ??= (t, kind, sw) => SmashLine(_smashPlayer, t, kind, sw);
                _smash.Skipped = _smashLeftLine ??= SmashLeftLine;
            }
            else
            {
                _smash.Hit = null;
                _smash.Skipped = null;
            }
            var started = LootLoop.StopwatchMicros();
            var cutSkipped = _hold.Covers(entity);   // a tree with a skipped item comes down only while its drops are held
            if (due) _smash.Run(entity, at, state.Settings, limits, state.Filter, cutSkipped);
            else _smash.Resume(entity, at, state.Settings, limits, state.Filter, cutSkipped);
            var spent = LootLoop.StopwatchMicros() - started;
            if (spent > LootLoop.SlowStepMicros && _loop.SlowLineDue(now))
            {
                var w = _smash.LastRun;
                KeyLine($"slow smash: {LootLoop.Ms(spent)} ms in one server step for player {entity}: {w.InReach} candidates in reach, " +
                        $"{w.Looked} looked at, {w.New} new (Spawn.Inspect {LootLoop.Ms(w.InspectMicros)} ms, slowest call " +
                        $"{LootLoop.Ms(w.SlowestInspect)} ms){(w.Stopped ? "; the rest goes on in the next server step" : "")}");
            }
        }
    }

    /// <summary>kiln.log, once per world: smashing's first look that line of sight could not answer (the loop has its
    /// own line, KilnGame.SightUnknownLine). The counter log's smashSight= counts them all.</summary>
    internal static string SmashUnknownLine(string? reason) =>
        $"smash: line of sight did not answer ({reason ?? "no reason given"}) for a target in reach: with Only what I " +
        $"can see on it is left, and asked again after {Smash.SightRetryMs / 1000} s (counter log: smashSight=visible/hidden/unknown/later)";

    /// <summary>counterLog: one line per smash hit, with the switches the server used for that player.</summary>
    private void SmashLine(EntityId player, SmashTarget t, SmashKind kind, SmashSwitches sw) =>
        _diag?.Write($"smash: player {player} hit {Spawn.Template(t.Template)?.Name ?? t.Template.ToString()} as " +
                     $"{SmashTable.WordOf(kind)} (stones {B(sw.Stones)}, buildables {B(sw.Buildables)}, trees {B(sw.Trees)}, hives {B(sw.Hives)})");

    /// <summary>counterLog: why a pass smashed nothing (a save zone) or left a buildable prop or a tree the item filter
    /// leaves (0.2.24), once each (Smash.Skipped).</summary>
    private void SmashLeftLine(EntityId player, Guid? template, string why) =>
        _diag?.Write(template is { } g
            ? $"smash: player {player} left {Spawn.Template(g)?.Name ?? g.ToString()}: {why}"
            : $"smash: player {player} {why}");

    /// <summary>counterLog: the switches a player's settings came with, as the server applies them.</summary>
    private void SettingsLine(EntityId player, string how)
    {
        if (_config?.Value.CounterLog != true || _loop is null) return;
        var s = _loop.SettingsOf(player);
        _diag?.Write($"settings: player {player} ({how}): looting {B(s.Looting)}, corpsesOnly {B(s.CorpsesOnly)}, groundLoot {B(s.GroundLoot)}, stones {B(s.Stones)}, oldBooks {B(s.OldBooks)}, " +
                     $"collectibles {B(s.Collectibles)}, plants {B(s.Plants)}, critters {B(s.Critters)}, crops {B(s.Crops)}, " +
                     $"cropsInBase {B(s.CropsInBase)}, animalProduce {B(s.AnimalProduce)}, fish {B(s.Fish)}, " +
                     $"corpses {B(s.Corpses)}, bosses {B(s.Bosses)}, elites {B(s.Elites)}, chests {B(s.Chests)}, " +
                     $"smash {B(s.Smash)}, buildables {B(s.SmashBuildables)}, fellTrees {B(s.FellTrees)}, treesWithSkipped {s.TreesWithSkipped}, " +
                     $"hives {B(s.SmashHives)}, blastMining {B(s.BlastMining)}, radius {s.Radius:0} " +
                     $"(ground {s.GroundRadius:0}, collectibles {s.CollectiblesRadius:0}, plants {s.PlantsRadius:0}, " +
                     $"crops {s.CropsRadius:0}, corpses {s.CorpsesRadius:0}, chests {s.ChestsRadius:0}), " +
                     $"height {s.HeightAbove:0}/{s.HeightBelow:0}, filter {s.ItemFilter}, lootSkippedInBase {B(s.LootSkippedInBase)}, " +
                     $"skip \"{SkipText(s.SkipList)}\", only \"{Short(s.OnlyList)}\"");
    }

    /// <summary>The skip list for the settings line, whole up to <see cref="MaxSkipText"/> characters (0.2.16: it was cut
    /// at 80, so a log could not show what else was on it); a longer one ends after its last whole entry within that,
    /// with how many more there are. A quote is written as \" so it cannot end the quoted list, a line break or other
    /// control character as a space so it cannot start a log line of its own.</summary>
    internal static string SkipText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var cut = text.Length;
        if (cut > MaxSkipText)
        {
            cut = text.LastIndexOf(',', MaxSkipText);   // after the last whole entry within the limit
            if (cut <= 0) cut = MaxSkipText;
        }
        var b = new System.Text.StringBuilder(cut + 24);
        foreach (var c in text.AsSpan(0, cut))
        {
            if (c == '"') b.Append("\\\"");
            else b.Append(char.IsControl(c) ? ' ' : c);
        }
        if (cut < text.Length)
        {
            var more = 0;
            foreach (var entry in text[cut..].Split(',')) if (!string.IsNullOrWhiteSpace(entry)) more++;
            b.Append(" ... and ").Append(more).Append(" more");
        }
        return b.ToString();
    }

    /// <summary>The most of the skip list one settings line shows (a list at the message bounds is about 25 KB).</summary>
    internal const int MaxSkipText = 4000;

    private static string Short(string? text) =>
        string.IsNullOrEmpty(text) ? "" : text.Length <= 80 ? text : text[..80] + "...";

    private void CounterLine()
    {
        if (_loop is null || _config?.Value.CounterLog != true || _clock.NowMs < _nextCounterLine) return;
        _nextCounterLine = _clock.NowMs + CounterLineMs;
        var c = _loop.Counters;
        if (c.PlayerScans == _lastCountedScans) return;   // only when something was scanned since the last line
        _lastCountedScans = c.PlayerScans;
        _diag?.Write(c.CountersLine() + " " + _smash.Sights.Text() + $" smashTreesLeft={_smash.TreesLeft} pickupHeld={_hold.Held}" +
                     $" plantGuardRefused={_loop.GuardRefused}" +
                     $" pullStopped={_pulls.Stopped} pullAgain={_pulls.Again} pullRestored={_pulls.Restored} pullKept={_pulls.Count} pullAdded={_pulls.Added} pullRuns={_pulls.Runs} {_pulls.DiagText()}" +
                     (_blast is { } b ? $" blast={b.Taken}/{b.Dug}/{b.Failed}/{b.Full}/{b.Unread}/{b.Faults} blastItems={b.Items}/{b.Short} blastConflicts={b.Conflicts} blastSeen={b.Seen}/{b.Matched} blastSkip=\"{b.Skip}\" blastPlayers={b.Players.Count} blastWatch=\"{b.States()}\" blastRoots={BlastMining.EcsState()}" : ""));
        _diag?.Write(c.TimingLine() + _loop.CallsText());
    }

    /// <summary>"/autoloot near" (tick thread): arms a NearReport for the player's surroundings; the next whole scan
    /// answers in the player's chat and in kiln.log.</summary>
    private void NearCommand(CommandContext ctx)
    {
        if (ctx.Count == 0 || !string.Equals(ctx.Arg(0), "near", StringComparison.OrdinalIgnoreCase))
            ctx.Fail("usage: /autoloot near");
        if (!_running || _loop is null || !_enabled || !_looting)
            ctx.Fail("Kiln Auto Loot does not loot in this world now (no world, enabled=false, or a Kiln service is missing; see kiln.log)");
        var player = ctx.Source.Player;
        if (player.IsNone || Kiln.Players.Find(player) is not { Position: { } at })
            ctx.Fail("run it as a player, in chat: it looks around you");
        else
        {
            var s = _loop!.SettingsOf(player);
            var reach = Math.Max(LootRules.SearchRadius(s), s.EnemyPause ? s.EnemyDistance : 0);
            IReadOnlyList<EntityId> others = [];
            if (Capabilities.Is("queries.overlap_origins") && Queries.EntitiesInSphere(at, reach, player) is { Ok: true } r)
                others = r.Entities;
            _loop.Explain(NearReport.Around(_loop.Game, player, at, reach, others, (log, chat) =>
            {
                foreach (var line in log) KeyLine(line);
                foreach (var line in chat) Chat.Tell(player, line);
            }));
            ctx.Reply("Kiln Auto Loot: looking at what is around you in the next scan; the answer follows.");
        }
    }

    private void KeyLine(string text)
    {
        Log?.Info(text);
        _diag?.Write(text);
    }

    private string? Status() =>
        _loop is null ? null : $"Kiln Auto Loot: {_loop.Players.Count} player(s); {_loop.Counters.Summary()}";

    private static int B(bool b) => b ? 1 : 0;
}
