using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;

namespace KahveCards.Server
{
    /// <summary>Bir oyuncu bağlantısı: gelen mesajlar kuyruğa, giden mesajlar sıralı gönderilir.</summary>
    public sealed class Conn
    {
        readonly WebSocket ws;
        readonly SemaphoreSlim sendLock = new SemaphoreSlim(1, 1);
        public readonly Channel<Msg> Inbox = Channel.CreateUnbounded<Msg>();
        public string Name = "Oyuncu";
        public volatile bool Closed;
        public Table Table;

        public Conn(WebSocket ws) { this.ws = ws; }

        public async Task SendAsync(Msg m)
        {
            if (Closed) return;
            var bytes = Encoding.UTF8.GetBytes(m.ToJson());
            await sendLock.WaitAsync();
            try { await ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None); }
            catch { Closed = true; }
            finally { sendLock.Release(); }
        }

        /// <summary>Bağlantı kapanana kadar okur; her mesajı onMessage'a verir.</summary>
        public async Task ReceiveLoop(Func<Msg, Task> onMessage)
        {
            var buf = new byte[8192];
            var sb = new StringBuilder();
            try
            {
                while (ws.State == WebSocketState.Open)
                {
                    var r = await ws.ReceiveAsync(buf, CancellationToken.None);
                    if (r.MessageType == WebSocketMessageType.Close) break;
                    sb.Append(Encoding.UTF8.GetString(buf, 0, r.Count));
                    if (!r.EndOfMessage) { if (sb.Length > 65536) break; continue; }
                    var m = Msg.Parse(sb.ToString());
                    sb.Clear();
                    if (m != null) await onMessage(m);
                }
            }
            catch { }
            finally
            {
                Closed = true;
                Inbox.Writer.TryComplete();
                try { if (ws.State == WebSocketState.Open) await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None); } catch { }
            }
        }
    }
}
