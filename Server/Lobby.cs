namespace KahveCards.Server
{
    /// <summary>
    /// Hızlı eşleştirme: her mod için bir bekleme odası. 4 insan dolunca ya da ilk oyuncu WaitSeconds
    /// beklediğinde masa açılır, boş koltuklara bot oturur (oyuncu hiç beklemez).
    /// </summary>
    public static class Lobby
    {
        public static float WaitSeconds = 8f;
        static readonly object gate = new object();
        static readonly Dictionary<string, List<Conn>> waiting = Modes.All.ToDictionary(m => m, _ => new List<Conn>());
        static readonly Dictionary<string, CancellationTokenSource> timers = new Dictionary<string, CancellationTokenSource>();

        public static async Task Handle(Conn c, Msg m)
        {
            switch (m.t)
            {
                case "hello":
                    c.Name = Clean(m.name);
                    await c.SendAsync(new Msg { t = "welcome" });
                    break;
                case "queue":
                    if (!Modes.Valid(m.mode)) { await c.SendAsync(new Msg { t = "error", msg = "Geçersiz mod" }); break; }
                    if (c.Table != null) break;
                    int n = Join(c, m.mode);
                    await NotifyQueued(m.mode);
                    break;
                case "cancel":
                    Leave(c);
                    break;
                default:
                    if (c.Table != null) c.Inbox.Writer.TryWrite(m); // oyun içi (act, ready)
                    break;
            }
        }

        static string Clean(string n)
        {
            n = (n ?? "").Trim();
            if (n.Length == 0) n = "Oyuncu";
            return n.Length > 16 ? n.Substring(0, 16) : n;
        }

        static int Join(Conn c, string mode)
        {
            List<Conn> start = null;
            int count;
            lock (gate)
            {
                foreach (var l in waiting.Values) l.Remove(c);
                var list = waiting[mode];
                list.RemoveAll(x => x.Closed);
                list.Add(c);
                count = list.Count;
                if (list.Count >= 4)
                {
                    start = list.Take(4).ToList();
                    list.RemoveRange(0, 4);
                    if (timers.TryGetValue(mode, out var t)) { t.Cancel(); timers.Remove(mode); }
                }
                else if (!timers.ContainsKey(mode))
                {
                    var cts = new CancellationTokenSource();
                    timers[mode] = cts;
                    _ = StartAfterWait(mode, cts.Token);
                }
            }
            if (start != null) _ = new Table(mode, start).Run();
            return count;
        }

        static async Task StartAfterWait(string mode, CancellationToken ct)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(WaitSeconds), ct); } catch { return; }
            List<Conn> start;
            lock (gate)
            {
                timers.Remove(mode);
                var list = waiting[mode];
                list.RemoveAll(x => x.Closed);
                if (list.Count == 0) return;
                start = list.Take(4).ToList();
                list.RemoveRange(0, start.Count);
                if (list.Count > 0) { var cts = new CancellationTokenSource(); timers[mode] = cts; _ = StartAfterWait(mode, cts.Token); }
            }
            _ = new Table(mode, start).Run();
        }

        static async Task NotifyQueued(string mode)
        {
            List<Conn> list;
            lock (gate) list = waiting[mode].ToList();
            foreach (var c in list) await c.SendAsync(new Msg { t = "queued", mode = mode, humans = list.Count });
        }

        public static void Leave(Conn c)
        {
            lock (gate) foreach (var l in waiting.Values) l.Remove(c);
        }

        public static int WaitingCount { get { lock (gate) return waiting.Values.Sum(l => l.Count); } }
    }
}
