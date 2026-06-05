using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Timers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace SimpleDiscordRelay
{
    public class HudManager
    {
        private readonly Main _plugin;
        private readonly ConcurrentQueue<string> _messageQueue = new();
        private int _isHudBusy;

        public HudManager(Main plugin)
        {
            _plugin = plugin;
        }

        public void EnqueueMessage(string html)
        {
            _messageQueue.Enqueue(html);
            if (Interlocked.CompareExchange(ref _isHudBusy, 1, 0) == 0)
            {
                Server.NextFrame(ProcessQueue);
            }
        }

        private void ProcessQueue()
        {
            if (!_messageQueue.TryDequeue(out var htmlToShow))
            {
                Interlocked.Exchange(ref _isHudBusy, 0);
                if (!_messageQueue.IsEmpty && Interlocked.CompareExchange(ref _isHudBusy, 1, 0) == 0)
                {
                    Server.NextFrame(ProcessQueue);
                }
                return;
            }
            
            var targetPlayers = Utilities.GetPlayers().Where(p => !p.IsBot).ToList();
            
            if (targetPlayers.Count == 0)
            {
                ProcessQueue();
                return;
            }
            
            HudTimerState timerState = new(this, htmlToShow, targetPlayers);
            timerState.StartTimer(_plugin);
        }

        public void Clear()
        {
            Interlocked.Exchange(ref _isHudBusy, 0);
            _messageQueue.Clear();
        }
        
        private class HudTimerState
        {
            private readonly HudManager _manager;
            private readonly string _htmlToShow;
            private readonly List<CCSPlayerController> _targetPlayers;
            private readonly int _repeatCount;
            private int _currentRepeat;
            private Timer? _timer;

            public HudTimerState(HudManager manager, string html, List<CCSPlayerController> players)
            {
                _manager = manager;
                _htmlToShow = html;
                _targetPlayers = players;

                float duration = Main.SDRConfig.HudEmojiDuration;
                float interval = 0.1f;
                _repeatCount = (int)(duration / interval);
            }

            public void StartTimer(Main plugin)
            {
                _timer = plugin.AddTimer(0.1f, Tick, TimerFlags.REPEAT | TimerFlags.STOP_ON_MAPCHANGE);
            }

            private void Tick()
            {
                if (_currentRepeat >= _repeatCount)
                {
                    _timer?.Kill();
                    foreach (var player in _targetPlayers)
                    {
                        if (IsConnectedPlayer(player))
                        {
                            player.PrintToCenterHtml(" ");
                        }
                    }
                    _manager.ProcessQueue();
                    return;
                }

                foreach (var player in _targetPlayers)
                {
                    if (IsConnectedPlayer(player))
                    {
                        player.PrintToCenterHtml(_htmlToShow);
                    }
                }
                _currentRepeat++;
            }

            private static bool IsConnectedPlayer(CCSPlayerController player)
            {
                return player.IsValid && player.Connected == PlayerConnectedState.Connected;
            }
        }
    }
}
