using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Entities;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using Discord;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace SimpleDiscordRelay
{
    public static class Events
    {
        private class PlayerData
        {
            public string Name { get; init; } = string.Empty;
            public string SteamId64 { get; init; } = string.Empty;
            public string SteamProfileUrl { get; init; } = string.Empty;
            public string IpAddress { get; init; } = string.Empty;
            public string Flag { get; init; } = string.Empty;
            public string CountryName { get; init; } = string.Empty;
        }

        private class PendingDisconnect
        {
            public PlayerData Data { get; init; } = new();
            public required Timer Timer { get; init; }
            public int PlayerSlot { get; init; }
        }

        public readonly record struct SteamIdentity(string SteamId64, string ProfileUrl);
        
        private static readonly Dictionary<int, PlayerData> _playerData = [];
        private static readonly HashSet<string> _suppressedPlayers = [];
        private static readonly Dictionary<int, PendingDisconnect> _pendingDisconnects = [];
        private static readonly Dictionary<int, SteamIdentity> _authorizedSteamIds = [];
        private static readonly Dictionary<int, string> _ipAddresses = [];

        private const ulong SteamId64Base = 76561197960265728UL;
        private const uint InvalidAccountId = uint.MaxValue;

        private static string _lastMapChangeAnnounced = string.Empty;
        private static bool _isMapChanging;
        private static Main? _plugin;
        private static Timer? _cleanupTimer;
        
        private static HashSet<string> _mapBlacklistHashSet = [];

        public static void Init(Main plugin)
        {
            _plugin = plugin;

            plugin.RegisterEventHandler<EventPlayerConnectFull>(OnPlayerConnectFull, HookMode.Post);
            plugin.RegisterListener<Listeners.OnClientConnect>(OnClientConnect);
            plugin.RegisterListener<Listeners.OnClientAuthorized>(OnClientAuthorized);
            plugin.RegisterListener<Listeners.OnClientDisconnect>(OnClientDisconnect);
            plugin.RegisterListener<Listeners.OnMapStart>(OnMapStart);
            plugin.RegisterListener<Listeners.OnMapEnd>(OnMapEnd);
        }

        public static void SetMapBlacklist(List<string> mapBlacklist)
        {
            _mapBlacklistHashSet = new(mapBlacklist, StringComparer.OrdinalIgnoreCase);
        }

        private static void OnMapEnd()
        {
            _isMapChanging = true;
            foreach (var pending in _pendingDisconnects.Values)
            {
                pending.Timer.Kill();
            }
            _pendingDisconnects.Clear();
            _suppressedPlayers.Clear();
            _authorizedSteamIds.Clear();
            _ipAddresses.Clear();
            foreach (var player in _playerData.Values)
            {
                _suppressedPlayers.Add(player.SteamId64);
            }
        }

        private static void OnMapStart(string mapName)
        {
            Main.CurrentMapName = mapName;
            _playerData.Clear();
            _authorizedSteamIds.Clear();
            _ipAddresses.Clear();
            
            if (Main.SDRConfig.EnableMapChangeMessage && _lastMapChangeAnnounced != mapName)
            {
                if (!_mapBlacklistHashSet.Contains(mapName))
                {
                    var embed = new EmbedBuilder()
                        .WithColor(new Color(Main.SDRConfig.MapChangeColor))
                        .WithDescription(Main.SDRConfig.MapChangeMessage.Replace("{map}", mapName))
                        .Build();
                    DiscordMessageQueue.QueueMessage(Main.SDRConfig.NotificationChannelId, embed);
                }
                _lastMapChangeAnnounced = mapName;
            }

            _cleanupTimer?.Kill();
            _cleanupTimer = _plugin?.AddTimer(15.0f, () =>
            {
                _isMapChanging = false;
                _suppressedPlayers.Clear();
            }, TimerFlags.STOP_ON_MAPCHANGE);
        }

        private static HookResult OnPlayerConnectFull(EventPlayerConnectFull @event, GameEventInfo info)
        {
            var player = @event.Userid;
            if (player is null || !player.IsValid || player.IsBot || !TryBuildPlayerData(player, out var newPlayerData))
                return HookResult.Continue;

            if (_pendingDisconnects.Remove(player.Slot, out var pending))
            {
                pending.Timer.Kill();

                if (pending.Data.SteamId64 == newPlayerData.SteamId64)
                {
                    _playerData[player.Slot] = newPlayerData;
                    return HookResult.Continue;
                }

                SendDiscordLeaveNotification(pending.Data);
                SendInGameLeaveNotification(pending.Data);
                _playerData.Remove(player.Slot);
            }

            if (_suppressedPlayers.Contains(newPlayerData.SteamId64))
            {
                _playerData[player.Slot] = newPlayerData;
                _suppressedPlayers.Remove(newPlayerData.SteamId64);
                return HookResult.Continue;
            }

            if (_playerData.TryAdd(player.Slot, newPlayerData))
            {
                SendDiscordJoinNotification(newPlayerData);
                SendInGameJoinNotification(newPlayerData);
            }
            return HookResult.Continue;
        }

        public static void SeedConnectedPlayers()
        {
            foreach (var player in Utilities.GetPlayers().Where(p => !p.IsBot))
            {
                if (TryBuildPlayerData(player, out var playerData))
                {
                    _playerData[player.Slot] = playerData;
                }
            }
        }

        private static bool TryBuildPlayerData(CCSPlayerController player, out PlayerData playerData)
        {
            playerData = new();
            if (!TryGetPlayerSteamIdentity(player, out var steamIdentity))
            {
                return false;
            }

            string ipAddress = _ipAddresses.GetValueOrDefault(player.Slot) ?? player.IpAddress ?? string.Empty;
            var geoInfo = GeoIP.GetGeoInfo(ipAddress);

            playerData = new()
            {
                Name = player.PlayerName,
                SteamId64 = steamIdentity.SteamId64,
                SteamProfileUrl = steamIdentity.ProfileUrl,
                IpAddress = ipAddress,
                Flag = geoInfo.FlagEmoji,
                CountryName = geoInfo.CountryName
            };
            return true;
        }

        private static void OnClientDisconnect(int playerSlot)
        {
            _authorizedSteamIds.Remove(playerSlot);
            _ipAddresses.Remove(playerSlot);

            if (!_playerData.TryGetValue(playerSlot, out var playerData))
                return;

            if (_isMapChanging) return;

            var timer = _plugin?.AddTimer(1.5f, () =>
            {
                if (_pendingDisconnects.Remove(playerSlot))
                {
                    SendDiscordLeaveNotification(playerData);
                    SendInGameLeaveNotification(playerData);
                    
                    _playerData.Remove(playerSlot);
                }
            }, TimerFlags.STOP_ON_MAPCHANGE);
            if (timer is null) return;

            _pendingDisconnects[playerSlot] = new() { Data = playerData, Timer = timer, PlayerSlot = playerSlot };
        }

        private static void SendDiscordJoinNotification(PlayerData playerData)
        {
            if (!Main.SDRConfig.EnableJoinMessage) return;

            string description = $"{playerData.Flag} [**{playerData.Name}**]({playerData.SteamProfileUrl}) {Main.SDRConfig.JoinMessage}";
            var embed = new EmbedBuilder()
                .WithColor(new Color(Main.SDRConfig.JoinColor))
                .WithDescription(description)
                .Build();
            DiscordMessageQueue.QueueMessage(Main.SDRConfig.NotificationChannelId, embed);
        }

        private static void SendInGameJoinNotification(PlayerData playerData)
        {
            if (!Main.SDRConfig.InGameNotifications.Enabled) return;

            StringBuilder joinMsgBuilder = new(Main.SDRConfig.InGameNotifications.JoinMessageFormat);
            joinMsgBuilder.Replace("{player_name}", playerData.Name);
            joinMsgBuilder.Replace("{steam_id}", playerData.SteamId64);
            joinMsgBuilder.Replace("{country_name}", playerData.CountryName);
            Server.PrintToChatAll(joinMsgBuilder.ToString());
        }
        
        private static void SendDiscordLeaveNotification(PlayerData playerData)
        {
            if (!Main.SDRConfig.EnableLeaveMessage) return;

            string description = $"{playerData.Flag} [**{playerData.Name}**]({playerData.SteamProfileUrl}) {Main.SDRConfig.LeaveMessage}";
            var embed = new EmbedBuilder()
                .WithColor(new Color(Main.SDRConfig.LeaveColor))
                .WithDescription(description)
                .Build();
            DiscordMessageQueue.QueueMessage(Main.SDRConfig.NotificationChannelId, embed);
        }

        private static void SendInGameLeaveNotification(PlayerData playerData)
        {
            if (!Main.SDRConfig.InGameNotifications.Enabled) return;

            StringBuilder leaveMsgBuilder = new(Main.SDRConfig.InGameNotifications.LeaveMessageFormat);
            leaveMsgBuilder.Replace("{player_name}", playerData.Name);
            leaveMsgBuilder.Replace("{steam_id}", playerData.SteamId64);
            leaveMsgBuilder.Replace("{country_name}", playerData.CountryName);
            Server.PrintToChatAll(leaveMsgBuilder.ToString());
        }
        
        public static string GetPlayerFlag(int playerSlot)
        {
            if (_playerData.TryGetValue(playerSlot, out var data) && !string.IsNullOrEmpty(data.Flag))
            {
                return data.Flag;
            }
            return "\ud83c\udff3\ufe0f";
        }

        private static void OnClientAuthorized(int playerSlot, SteamID steamId)
        {
            if (TryNormalizeSteamIdentity(steamId, out var identity))
            {
                _authorizedSteamIds[playerSlot] = identity;
            }
            else
            {
                _authorizedSteamIds.Remove(playerSlot);
            }
        }

        private static void OnClientConnect(int playerSlot, string name, string ipAddress)
        {
            _ipAddresses[playerSlot] = ipAddress;
        }

        public static bool TryGetPlayerSteamIdentity(CCSPlayerController player, out SteamIdentity identity)
        {
            if (_authorizedSteamIds.TryGetValue(player.Slot, out identity))
            {
                return true;
            }

            if (TryNormalizeSteamIdentity(player.AuthorizedSteamID, out identity))
            {
                _authorizedSteamIds[player.Slot] = identity;
                return true;
            }

            identity = default;
            return false;
        }

        private static bool TryNormalizeSteamIdentity(SteamID? steamId, out SteamIdentity identity)
        {
            identity = default;
            if (steamId is null || !steamId.IsValid()) return false;

            ulong value = steamId.SteamId64;

            if (value <= SteamId64Base)
            {
                return false;
            }

            ulong accountId = value - SteamId64Base;

            if (accountId == 0 || accountId == InvalidAccountId)
            {
                return false;
            }

            identity = new(value.ToString(), steamId.ToCommunityUrl().ToString());
            return true;
        }

        public static void Dispose()
        {
            _cleanupTimer?.Kill();
            foreach (var p in _pendingDisconnects.Values) p.Timer.Kill();
            _playerData.Clear();
            _suppressedPlayers.Clear();
            _pendingDisconnects.Clear();
            _authorizedSteamIds.Clear();
            _ipAddresses.Clear();
            _plugin = null;
        }
    }
}
