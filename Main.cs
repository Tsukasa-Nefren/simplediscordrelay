using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using Discord;
using Discord.WebSocket;
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web;
using Microsoft.Extensions.Logging;
using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace SimpleDiscordRelay
{
    [MinimumApiVersion(369)]
    public partial class Main : BasePlugin
    {
        public override string ModuleName => "Simple Discord Relay";
        public override string ModuleVersion => "1.1";
        public override string ModuleAuthor => "Tsukasa";

        public static Config SDRConfig { get; private set; } = null!;
        public static DiscordHelper? Discord { get; private set; }
        public static Main? Instance { get; private set; }
        
        public static string CurrentMapName = "Lobby";
        private Timer? _statusUpdateTimer;
        private HudManager? _hudManager;
        private Timer? _inviteAnnouncerTimer;

        [GeneratedRegex("<a?:\\w+:\\d+>", RegexOptions.Compiled)]
        private static partial Regex EmojiRegex();

        public override void Load(bool hotReload)
        {
            Instance = this;
            
            _hudManager = new(this);
            RegisterListener<Listeners.OnMapEnd>(_hudManager.Clear);

            Config.SetPluginDirectory(ModuleDirectory);
            try
            {
                SDRConfig = Config.LoadConfig();
            }
            catch (Exception ex)
            {
                LogError(ex, "Failed to load config");
                TerminateSelf("ERROR: Failed to load config.");
                return;
            }
            
            Events.SetMapBlacklist(SDRConfig.MapBlacklist);

            if (string.IsNullOrEmpty(SDRConfig.BotToken) || SDRConfig.BotToken == "YOUR_DISCORD_BOT_TOKEN")
            {
                TerminateSelf("ERROR: Discord Bot Token is not configured.");
                return;
            }

            string geoIpDbPath = Path.Combine(ModuleDirectory, "GeoIP", "GeoLite2-Country.mmdb");
            GeoIP.Init(geoIpDbPath);

            DiscordMessageQueue.Start();

            Discord = new(SDRConfig.BotToken);
            Discord.OnBotReady += OnBotReady;

            if (SDRConfig.EnableDiscordToGameRelay)
                Discord.OnDiscordMessageReceived += OnDiscordMessage;
            Discord.Start();

            ChatRelay.Init(this);
            Events.Init(this);
            Server.NextFrame(Events.SeedConnectedPlayers);
            
            StartInviteAnnouncerTimer();
            
            LogInformation("Loaded successfully.");
        }

        public static void LogInformation(string message)
        {
            if (Instance?.Logger is { } logger) logger.LogInformation("{Message}", message);
            else Console.WriteLine(message);
        }

        public static void LogWarning(string message)
        {
            if (Instance?.Logger is { } logger) logger.LogWarning("{Message}", message);
            else Console.WriteLine(message);
        }

        public static void LogError(string message)
        {
            if (Instance?.Logger is { } logger) logger.LogError("{Message}", message);
            else Console.WriteLine(message);
        }

        public static void LogError(Exception exception, string message)
        {
            if (Instance?.Logger is { } logger) logger.LogError(exception, "{Message}", message);
            else Console.WriteLine($"{message}: {exception}");
        }
        
        private void OnBotReady()
        {
            Server.NextFrame(StartStatusUpdateTimer);
        }

        private void StartStatusUpdateTimer()
        {
            if (SDRConfig.BotStatus.Enabled)
            {
                _statusUpdateTimer?.Kill();
                _statusUpdateTimer = AddTimer(SDRConfig.BotStatus.UpdateInterval, UpdateBotStatus, TimerFlags.REPEAT);
            }
        }

        private void UpdateBotStatus()
        {
            if (Discord is null) return;

            int playerCount = Utilities.GetPlayers().Count(p => !p.IsBot);
            
            StringBuilder statusBuilder = new(SDRConfig.BotStatus.Format);
            statusBuilder.Replace("{map}", CurrentMapName);
            statusBuilder.Replace("{players}", playerCount.ToString());
            statusBuilder.Replace("{max_players}", Server.MaxPlayers.ToString());
            
            _ = Discord.SetActivityAsync(statusBuilder.ToString(), SDRConfig.BotStatus.ActivityType);
        }
        
        private void OnDiscordMessage(SocketMessage message)
        {
            if (message.Author.IsBot || message.Channel.Id != SDRConfig.ChatRelayChannelId) return;

            var sticker = message.Stickers.FirstOrDefault();
            var customEmojis = message.Tags.Where(t => t.Type == TagType.Emoji).Select(t => t.Value).OfType<Emote>().ToList();

            string displayName = (message.Author as SocketGuildUser)?.DisplayName ?? message.Author.Username;
            string username = message.Author.Username;
            string rawContent = message.Content;
            string safeDisplayName = HttpUtility.HtmlEncode(displayName);
            string safeUsername = HttpUtility.HtmlEncode(username);

            if (SDRConfig.EnableHudMessageForSticker && sticker is not null)
            {
                if (sticker.Format != StickerFormatType.Lottie)
                {
                    string stickerUrl = $"https://cdn.discordapp.com/stickers/{sticker.Id}.png";
                
                    StringBuilder hudBuilder = new(SDRConfig.DiscordToGameHudStickerFormat);
                    hudBuilder.Replace("{user}", safeDisplayName);
                    hudBuilder.Replace("{username}", safeUsername);
                    hudBuilder.Replace("{user_id}", message.Author.Id.ToString());
                    hudBuilder.Replace("{sticker_url}", stickerUrl);

                    _hudManager?.EnqueueMessage(hudBuilder.ToString());
                    return; 
                }
            }
            
            if (SDRConfig.EnableHudMessageForEmoji && customEmojis.Count > 0)
            {
                string emojiImagesHtml = string.Join(" ", customEmojis.Select(e => $"<img src='{e.Url}'>"));
                string messageWithoutEmojiCodes = EmojiRegex().Replace(rawContent, "").Trim();

                string safeMessage = HttpUtility.HtmlEncode(messageWithoutEmojiCodes).Replace("\n", "<br>");

                StringBuilder hudBuilder = new(SDRConfig.DiscordToGameHudFormat);
                hudBuilder.Replace("{user}", safeDisplayName);
                hudBuilder.Replace("{username}", safeUsername);
                hudBuilder.Replace("{user_id}", message.Author.Id.ToString());
                hudBuilder.Replace("{emojis}", emojiImagesHtml);
                hudBuilder.Replace("{message}", safeMessage);
                
                _hudManager?.EnqueueMessage(hudBuilder.ToString());
            }
            else if (!string.IsNullOrWhiteSpace(rawContent))
            {
                StringBuilder chatBuilder = new(SDRConfig.DiscordToGameFormat);
                chatBuilder.Replace("{user}", SanitizeChatValue(displayName));
                chatBuilder.Replace("{username}", SanitizeChatValue(username));
                chatBuilder.Replace("{user_id}", message.Author.Id.ToString());
                chatBuilder.Replace("{message}", SanitizeChatValue(rawContent));

                Server.NextFrame(() => Server.PrintToChatAll(chatBuilder.ToString()));
            }
        }

        private static string SanitizeChatValue(string value)
        {
            return string.Concat(value.Select(c => char.IsControl(c) ? ' ' : c)).Trim();
        }

        private void StartInviteAnnouncerTimer()
        {
            _inviteAnnouncerTimer?.Kill();
            var announcerConfig = SDRConfig.DiscordInviteAnnouncer;

            if (announcerConfig.Enabled && 
                !string.IsNullOrWhiteSpace(announcerConfig.InviteLink) && 
                announcerConfig.InviteLink != "https://discord.gg/your-invite-code")
            {
                _inviteAnnouncerTimer = AddTimer(announcerConfig.AnnounceIntervalSeconds, AnnounceDiscordLink, TimerFlags.REPEAT);
            }
        }

        private void AnnounceDiscordLink()
        {
            if (Utilities.GetPlayers().Any(p => !p.IsBot))
            {
                var announcerConfig = SDRConfig.DiscordInviteAnnouncer;
                string message = announcerConfig.AnnounceMessageFormat.Replace("{link}", announcerConfig.InviteLink);
                Server.PrintToChatAll(message);
            }
        }

        public override void Unload(bool hotReload)
        {
            _hudManager?.Clear();
            DiscordMessageQueue.Stop();

            Discord?.OnBotReady -= OnBotReady;
            Discord?.OnDiscordMessageReceived -= OnDiscordMessage;
            Discord?.Dispose();
            
            _statusUpdateTimer?.Kill();
            _inviteAnnouncerTimer?.Kill();
            Events.Dispose();
            GeoIP.Dispose();
            Instance = null;
        }
    }
}
