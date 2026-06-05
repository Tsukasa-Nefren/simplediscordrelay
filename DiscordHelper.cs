using Discord;
using Discord.WebSocket;
using System;
using System.Threading.Tasks;

namespace SimpleDiscordRelay
{
    public class DiscordHelper : IDisposable
    {
        private readonly DiscordSocketClient _client;
        private readonly string _token;
        private Task _connectionTask = Task.CompletedTask;
        private bool _disposed;
        public event Action<SocketMessage>? OnDiscordMessageReceived;
        public event Action? OnBotReady;
        public bool IsConnected => _client.ConnectionState == ConnectionState.Connected;

        public DiscordHelper(string token)
        {
            _token = token;
            _client = new(new DiscordSocketConfig
            {
                GatewayIntents = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.MessageContent
            });

            _client.Log += LogAsync;
            _client.MessageReceived += MessageReceivedHandler;
            _client.Ready += OnClientReady;
        }

        public void Start()
        {
            if (_disposed || !_connectionTask.IsCompleted) return;
            _connectionTask = ConnectAsync(_token);
        }

        private async Task ConnectAsync(string token)
        {
            try
            {
                await _client.LoginAsync(TokenType.Bot, token);
                if (_disposed) return;

                await _client.StartAsync();
            }
            catch (Exception ex)
            {
                if (!_disposed)
                {
                    Main.LogError(ex, "[Discord] Login/Start failed");
                }
            }
        }

        private Task OnClientReady()
        {
            OnBotReady?.Invoke();
            return Task.CompletedTask;
        }

        private Task MessageReceivedHandler(SocketMessage message)
        {
            OnDiscordMessageReceived?.Invoke(message);
            return Task.CompletedTask;
        }

        private Task LogAsync(LogMessage msg)
        {
            if (msg.Exception is not null)
            {
                Main.LogError(msg.Exception, $"[Discord] {msg.Severity}: {msg.Message} (Source: {msg.Source})");
            }
            else if (msg.Severity <= LogSeverity.Error)
            {
                Main.LogError($"[Discord] {msg.Severity}: {msg.Message} (Source: {msg.Source})");
            }
            else if (msg.Severity == LogSeverity.Warning)
            {
                Main.LogWarning($"[Discord] {msg.Severity}: {msg.Message} (Source: {msg.Source})");
            }
            else
            {
                Main.LogInformation($"[Discord] {msg.Severity}: {msg.Message} (Source: {msg.Source})");
            }
            return Task.CompletedTask;
        }

        public async Task SetActivityAsync(string text, BotActivityType activityType)
        {
            if (!IsConnected)
                return;

            await _client.SetActivityAsync(new Game(text, (ActivityType)activityType));
        }

        public async Task SendMessage(ulong channelId, string message)
        {
            if (channelId == 0 || !IsConnected) return;
            if (await GetMessageChannelAsync(channelId) is { } channel) await channel.SendMessageAsync(message);
        }

        public async Task SendEmbed(ulong channelId, Embed embed)
        {
            if (channelId == 0 || !IsConnected) return;
            if (await GetMessageChannelAsync(channelId) is { } channel) await channel.SendMessageAsync(embed: embed);
        }

        private async Task<IMessageChannel?> GetMessageChannelAsync(ulong channelId)
        {
            if (_client.GetChannel(channelId) is IMessageChannel cachedChannel)
                return cachedChannel;

            return await _client.GetChannelAsync(channelId) as IMessageChannel;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _client.Ready -= OnClientReady;
            _client.MessageReceived -= MessageReceivedHandler;
            _client.Log -= LogAsync;
            try { _connectionTask.Wait(5000); } catch { }
            try { _client.StopAsync().GetAwaiter().GetResult(); } catch { }
            _client.Dispose();
        }
    }
}
