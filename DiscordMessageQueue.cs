using Discord;
using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace SimpleDiscordRelay
{
    public class QueuedMessage
    {
        public ulong ChannelId { get; set; }
        public Embed? Embed { get; set; }
        public string? TextMessage { get; set; }
    }

    public static class DiscordMessageQueue
    {
        private static readonly ConcurrentQueue<QueuedMessage> _messageQueue = new();
        private static CancellationTokenSource? _cancellationTokenSource;
        private static Task? _processingTask;
        private static bool _isProcessing;

        public static void Start()
        {
            if (_isProcessing) return;
            
            _isProcessing = true;
            _cancellationTokenSource = new();
            _processingTask = Task.Run(ProcessQueue, _cancellationTokenSource.Token);
            Main.LogInformation("Message queue started.");
        }

        public static void Stop()
        {
            if (!_isProcessing) return;
            
            var cancellationTokenSource = _cancellationTokenSource;
            cancellationTokenSource?.Cancel();
            try { _processingTask?.Wait(5000); } catch { }

            cancellationTokenSource?.Dispose();
            _cancellationTokenSource = null;
            _processingTask = null;
            _isProcessing = false;
            Main.LogInformation("Message queue stopped.");
        }

        public static void QueueMessage(ulong channelId, Embed embed)
        {
            _messageQueue.Enqueue(new() { ChannelId = channelId, Embed = embed });
        }

        public static void QueueMessage(ulong channelId, string textMessage)
        {
            _messageQueue.Enqueue(new() { ChannelId = channelId, TextMessage = textMessage });
        }

        private static async Task ProcessQueue()
        {
            while (_isProcessing && _cancellationTokenSource?.Token.IsCancellationRequested == false)
            {
                try
                {
                    if (_messageQueue.TryDequeue(out var message))
                    {
                        if (Main.Discord is null || !Main.Discord.IsConnected)
                        {
                            _messageQueue.Enqueue(message);
                            await Task.Delay(1000, _cancellationTokenSource.Token);
                            continue;
                        }

                        await SendMessage(message);
                        await Task.Delay(300, _cancellationTokenSource.Token);
                    }
                    else
                    {
                        await Task.Delay(100, _cancellationTokenSource.Token);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Main.LogError(ex, "Message queue error");
                    await Task.Delay(1000);
                }
            }
        }

        private static async Task SendMessage(QueuedMessage message)
        {
            try
            {
                if (Main.Discord is null) return;
                
                if (message.Embed is not null)
                {
                    await Main.Discord.SendEmbed(message.ChannelId, message.Embed);
                }
                else if (!string.IsNullOrEmpty(message.TextMessage))
                {
                    await Main.Discord.SendMessage(message.ChannelId, message.TextMessage);
                }
            }
            catch (Exception ex)
            {
                Main.LogError(ex, $"Failed to send message to channel {message.ChannelId}");
            }
        }
    }
}
