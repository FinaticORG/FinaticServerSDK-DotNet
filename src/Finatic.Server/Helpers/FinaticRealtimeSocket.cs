// Hand-written (not generated).
#nullable enable
using System;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Finatic.Server
{
    /// <summary>
    /// The slice of a WebSocket the realtime client uses. The default is
    /// <see cref="ClientWebSocket"/>; tests and custom transports implement this.
    /// </summary>
    public interface IRealtimeSocket : IDisposable
    {
        /// <summary>Called for every text frame, in order. The next frame waits for the returned task.</summary>
        Func<string, Task>? OnMessage { get; set; }

        /// <summary>Called once with the close code when the connection ends (1006 when abnormal).</summary>
        Action<int>? OnClose { get; set; }

        /// <summary>Open the connection.</summary>
        Task ConnectAsync(Uri url, CancellationToken cancellationToken);

        /// <summary>Send a text frame.</summary>
        Task SendAsync(string text);

        /// <summary>Start a close handshake with <paramref name="code"/>.</summary>
        void Close(int code);
    }

    /// <summary>Default socket over <see cref="ClientWebSocket"/>.</summary>
    internal sealed class ClientWebSocketAdapter : IRealtimeSocket
    {
        private readonly ClientWebSocket _socket = new();
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        private readonly CancellationTokenSource _cts = new();
        private int _closed;

        public Func<string, Task>? OnMessage { get; set; }
        public Action<int>? OnClose { get; set; }

        public async Task ConnectAsync(Uri url, CancellationToken cancellationToken)
        {
            await _socket.ConnectAsync(url, cancellationToken).ConfigureAwait(false);
            _ = Task.Run(ReceiveLoop);
        }

        public async Task SendAsync(string text)
        {
            await _sendLock.WaitAsync(_cts.Token).ConfigureAwait(false);
            try
            {
                await _socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, _cts.Token).ConfigureAwait(false);
            }
            finally
            {
                _sendLock.Release();
            }
        }

        public void Close(int code)
        {
            if (Interlocked.Exchange(ref _closed, 1) == 1) return;
            OnMessage = null;
            OnClose = null;
            _ = Task.Run(async () =>
            {
                try { await _socket.CloseOutputAsync((WebSocketCloseStatus)code, null, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception) { /* already closed */ }
                finally { _cts.Cancel(); _socket.Dispose(); }
            });
        }

        private async Task ReceiveLoop()
        {
            var buffer = new byte[16 * 1024];
            var code = 1006;
            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    using var message = new System.IO.MemoryStream();
                    WebSocketReceiveResult result;
                    do
                    {
                        result = await _socket.ReceiveAsync(buffer, _cts.Token).ConfigureAwait(false);
                        if (result.MessageType == WebSocketMessageType.Close)
                        {
                            code = (int)(result.CloseStatus ?? (WebSocketCloseStatus)1005);
                            return;
                        }
                        message.Write(buffer, 0, result.Count);
                    } while (!result.EndOfMessage);
                    if (result.MessageType == WebSocketMessageType.Text && OnMessage is { } onMessage)
                        await onMessage(Encoding.UTF8.GetString(message.ToArray())).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                code = 1006;
            }
            finally
            {
                if (Interlocked.Exchange(ref _closed, 1) == 0)
                {
                    var onClose = OnClose;
                    OnMessage = null;
                    OnClose = null;
                    onClose?.Invoke(code);
                }
            }
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref _closed, 1);
            _cts.Cancel();
            _socket.Dispose();
        }
    }
}
