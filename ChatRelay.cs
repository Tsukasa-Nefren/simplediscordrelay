using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using Discord;

namespace SimpleDiscordRelay
{
    public static class ChatRelay
    {
        public static void Init(BasePlugin plugin)
        {
            if (Main.SDRConfig.EnableChatRelay)
            {
                plugin.RegisterListener<Listeners.OnPlayerChat>(OnChat);
            }
        }

        private static void OnChat(CCSPlayerController player, string message, bool isTeamChat)
        {
            if (player is null || !player.IsValid || player.IsBot || string.IsNullOrEmpty(player.PlayerName))
                return;

            if (Main.Discord is null)
            {
                Main.LogWarning("Discord is not initialized, cannot relay chat message.");
                return;
            }

            message = message.Trim();

            if (string.IsNullOrWhiteSpace(message))
                return;

            if (!Events.TryGetPlayerSteamIdentity(player, out var steamIdentity))
                return;

            string playerName = player.PlayerName;
            string prefix = isTeamChat ? "(Team) " : string.Empty;

            string flag = Events.GetPlayerFlag(player.Slot);

            string description = $"{prefix}{flag} [{playerName}]({steamIdentity.ProfileUrl}): {message}";

            var embed = new EmbedBuilder()
                .WithDescription(description)
                .WithColor(new Color(Main.SDRConfig.ChatColor))
                .Build();
            
            DiscordMessageQueue.QueueMessage(Main.SDRConfig.ChatRelayChannelId, embed);
        }
    }
}
