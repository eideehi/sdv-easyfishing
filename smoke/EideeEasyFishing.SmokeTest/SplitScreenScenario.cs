using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using HarmonyLib;
using Lidgren.Network;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Locations;
using StardewValley.Menus;
using StardewValley.Network;

namespace EideeEasyFishing.SmokeTest
{
    /// <summary>One unsaved farm, with a real local client in the same SMAPI process.</summary>
    internal sealed class SplitScreenScenario
    {
        public const string Name = "split-screen";

        private long _hostId;
        private long _guestId;
        private bool _started;
        private bool _joined;
        private string _guestState = "waiting for the second screen";
        private string _guestError;
        private Action _guestTick;

        // The game's split-screen server normally binds all interfaces. Restrict both peers
        // before their sockets open and use a private, OS-assigned port for this launch.
        private static NetServer _server;

        private static void BindLoopback(NetPeer __instance)
        {
            __instance.Configuration.LocalAddress = IPAddress.Loopback;
            if (__instance is NetServer server)
            {
                server.Configuration.Port = 0;
                _server = server;
            }
        }

        private static void ConnectLoopback(LidgrenClient __instance)
        {
            __instance.address = ServerEndpoint().ToString();
        }

        private static IPEndPoint ServerEndpoint()
        {
            if (_server?.Socket?.LocalEndPoint is not IPEndPoint endpoint || !IPAddress.Loopback.Equals(endpoint.Address))
                throw new InvalidOperationException("the split-screen server is not bound to loopback");
            return endpoint;
        }

        private static void InstallLoopbackGuards()
        {
            var harmony = new Harmony(typeof(SplitScreenScenario).FullName);
            void Install(Type type, string method, string prefix)
            {
                var original = AccessTools.DeclaredMethod(type, method, Type.EmptyTypes);
                var patch = AccessTools.DeclaredMethod(typeof(SplitScreenScenario), prefix);
                if (original == null || patch == null)
                    throw new MissingMethodException(type.FullName, method);
                harmony.Patch(original, prefix: new HarmonyMethod(patch));
                if (!Harmony.GetPatchInfo(original).Prefixes.Any(p => p.owner == harmony.Id && p.PatchMethod == patch))
                    throw new InvalidOperationException($"could not guard {type.Name}.{method}");
            }

            Install(typeof(NetPeer), nameof(NetPeer.Start), nameof(BindLoopback));
            Install(typeof(LidgrenClient), "connectImpl", nameof(ConnectLoopback));
        }

        // SMAPI invokes this in the farmhand's context, with the farmhand's Game1 statics.
        // Never switch instances manually or advance the host iterator from here.
        public void UpdateGuest()
        {
            try
            {
                KeepGuestRunning();
                if (_guestError == null) _guestTick?.Invoke();
            }
            catch (Exception ex)
            {
                _guestError = $"guest failed during {_guestState}: {ex}";
            }
        }

        private static void KeepGuestRunning()
        {
            Game1.saveOnNewDay = false;
            if (Game1.options != null) Game1.options.pauseWhenOutOfFocus = false;
        }

        private bool BothOnline()
        {
            return Context.IsWorldReady && Context.IsMultiplayer && Context.IsSplitScreen && !Context.HasRemotePlayers
                && GameRunner.instance.gameInstances.Count == 2 && Game1.getOnlineFarmers().Count == 2
                && Game1.getOnlineFarmers().Any(f => f.UniqueMultiplayerID == _hostId)
                && Game1.getOnlineFarmers().Any(f => f.UniqueMultiplayerID == _guestId)
                && Game1.player.UniqueMultiplayerID == (Context.IsMainPlayer ? _hostId : _guestId)
                && !Game1.saveOnNewDay && !Game1.options.pauseWhenOutOfFocus;
        }

        private void JoinGuest()
        {
            if (Game1.activeClickableMenu is FarmhandMenu menu)
            {
                if (!menu.client.connectionStarted) menu.client.connect();
                _guestState = $"farmhand menu: slots={menu.MenuSlots.Count} approving={menu.approvingFarmhand}";
                if (menu.approvingFarmhand || menu.MenuSlots.Count == 0) return;
                var slot = menu.MenuSlots.OfType<FarmhandMenu.FarmhandSlot>().Single();
                if (slot.Farmer.UniqueMultiplayerID != _guestId)
                    throw new InvalidOperationException("unexpected farmhand in the join menu");

                slot.Activate();
                // Activate replaces options, and SMAPI omits normal ticks during loading.
                KeepGuestRunning();
                _guestState = "loading the farmhand";
                return;
            }

            _guestState = $"screen={Context.ScreenId} mode={Game1.gameMode} client={Game1.IsClient} ready={Context.IsWorldReady} " +
                $"free={Context.IsPlayerFree} menu={Game1.activeClickableMenu?.GetType().Name ?? "none"}";
            if (!Game1.IsClient || Context.IsMainPlayer || !Context.IsPlayerFree || !BothOnline()) return;
            if (Game1.client is not LidgrenClient { readyToPlay: true } client
                || client.client.Socket.LocalEndPoint is not IPEndPoint local || !IPAddress.Loopback.Equals(local.Address)
                || !ServerEndpoint().Equals(client.client.ServerConnection?.RemoteEndPoint))
                throw new InvalidOperationException("the farmhand didn't join this launch's loopback server");

            _guestTick = null;
        }

        private IEnumerable<object> EnsureJoined(CheckContext context)
        {
            if (_joined) yield break;
            if (_started || GameRunner.instance.gameInstances.Count != 1 || Game1.multiplayerMode != 0 || Game1.server != null || Game1.client != null)
            {
                context.Fail($"expected a fresh single-player world before joining: {_guestState}");
                yield break;
            }
            _started = true;
            var cabin = Game1.getFarm().buildings.Select(b => b.GetIndoors()).OfType<Cabin>().Single();
            var farmhand = cabin.owner;
            farmhand.Name = "EefGuest";
            farmhand.isCustomized.Value = true;
            _hostId = Game1.player.UniqueMultiplayerID;
            _guestId = farmhand.UniqueMultiplayerID;
            if (_hostId == _guestId) throw new InvalidOperationException("the host and farmhand have the same ID");

            InstallLoopbackGuards();
            _guestTick = JoinGuest;
            GameRunner.instance.AddGameInstance(PlayerIndex.Two);
            IPEndPoint endpoint = ServerEndpoint();
            while (_guestError == null && (_guestTick != null || !BothOnline()))
            {
                context.Note($"joining {endpoint}: {_guestState}, host online={Game1.getOnlineFarmers().Count}");
                yield return null;
            }
            context.Guards.VerifyInstalled();
            if (_guestError != null || !context.Guards.AllPassed || !Game1.IsServer || !Context.IsMainPlayer || !Game1.server.IsLocalMultiplayerInitiatedServer()
                || !Game1.hasLocalClientsOnly || !WindowControl.IsMinimized())
            {
                context.Fail(_guestError ?? $"local-only host, window or save guard check failed: {_guestState}");
                yield break;
            }
            _joined = true;
        }

        public static IEnumerable<object> Join(CheckContext context)
        {
            var session = context.Facts.SplitScreen;
            foreach (object step in session.EnsureJoined(context)) yield return step;
            if (session._joined)
                context.Pass($"host + farmhand online on two SMAPI screens, distinct farmer IDs, local only at {ServerEndpoint()}, saves disabled | {session._guestState}");
        }

        public static IEnumerable<object> Fish(CheckContext context)
        {
            var session = context.Facts.SplitScreen;
            foreach (object step in session.EnsureJoined(context)) yield return step;
            if (!session._joined) yield break;

            ModAccess mod = context.Mod(out string error);
            if (mod == null || (error = Scenarios.ApplyRecastOptions(mod, context.Cleanup, autoRecast: true)) != null
                || !mod.TrySetConfig("AlwaysMagicBait", true, context.Cleanup, out error)
                || !mod.TrySetConfig("AlwaysCuriosityLure", true, context.Cleanup, out error))
            {
                context.Fail(error);
                yield break;
            }

            var host = new SplitScreenAngler(host: true);
            var guest = new SplitScreenAngler(host: false);
            using var hostSteps = host.Play(context, mod, guest).GetEnumerator();
            using var guestSteps = guest.Play(context, mod, host).GetEnumerator();
            session._guestState = "fishing";
            session._guestTick = () => guestSteps.MoveNext();
            try
            {
                while (true)
                {
                    string details = $"{host.Detail} | {guest.Detail}";
                    context.Note(details);
                    if (session._guestError != null || !session.BothOnline() || !WindowControl.IsMinimized())
                    {
                        context.Fail(Text.Join(session._guestError ?? "lost a player or the minimized window", details));
                        yield break;
                    }
                    hostSteps.MoveNext();
                    if (context.Status != null) yield break;
                    if (host.Continued && guest.Stopped && guest.HoldingCatch)
                    {
                        context.Pass($"{host.Detail} | {guest.Detail}");
                        yield break;
                    }
                    if (host.Synced && guest.Synced && !guest.StopRequested)
                    {
                        var capture = new CaptureOutcome();
                        foreach (object step in ScreenCapture.Capture(context.OutputDirectory, context.Check.Id, capture))
                        {
                            yield return step;
                            hostSteps.MoveNext();
                        }
                        if (!capture.Captured)
                        {
                            context.Fail(Text.Join(capture.Detail, details));
                            yield break;
                        }
                        context.Facts.Screenshots.Add(System.IO.Path.GetFileName(capture.Path));
                        guest.StopRequested = true;
                    }
                    yield return null;
                }
            }
            finally
            {
                session._guestTick = null;
            }
        }
    }
}
