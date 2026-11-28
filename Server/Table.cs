using System.Threading.Channels;
using KahveCards.Core;
using KahveCards.Core.Batak;
using KahveCards.Core.Bots;
using KahveCards.Core.King;

namespace KahveCards.Server
{
    /// <summary>
    /// Bir masa: 4 koltuk (insan veya bot), kuralları sunucu uygular. Her insan sadece kendi elini alır.
    /// İnsan süresinde (TurnSeconds) oynamazsa veya bağlantısı koparsa o hamleyi bot yapar.
    /// </summary>
    public sealed class Table
    {
        public static float TurnSeconds = 30f;
        public static int BotDelayMs = 700;
        public static int ReadySeconds = 12;
        public static int TablesFinished;

        class Seat { public Conn Conn; public string Name; public BotPersona Persona; public bool IsBot => Conn == null; }

        readonly string mode;
        readonly Seat[] seats = new Seat[4];
        readonly Random rng;
        readonly int seed;
        BatakGame batak;
        KingGame king;

        public Table(string mode, List<Conn> humans)
        {
            this.mode = mode;
            seed = Random.Shared.Next();
            rng = new Random(seed);
            var personas = BotPersona.All.OrderBy(_ => rng.Next()).ToList();
            // insanları rastgele koltuklara oturt
            var order = Enumerable.Range(0, 4).OrderBy(_ => rng.Next()).ToList();
            for (int i = 0; i < 4; i++) seats[i] = new Seat { Persona = personas[i] };
            for (int i = 0; i < humans.Count; i++)
            {
                var s = seats[order[i]];
                s.Conn = humans[i]; s.Name = humans[i].Name;
                humans[i].Table = this;
            }
            foreach (var s in seats) if (s.IsBot) s.Name = s.Persona.Name;
        }

        bool Alive(int p) => seats[p].Conn != null && !seats[p].Conn.Closed;
        bool AnyHumanAlive => Enumerable.Range(0, 4).Any(Alive);

        async Task Broadcast(Msg m)
        {
            for (int p = 0; p < 4; p++) if (Alive(p)) await seats[p].Conn.SendAsync(m);
        }

        public async Task Run()
        {
            int first = rng.Next(4);
            switch (mode)
            {
                case "Ihaleli": batak = new BatakGame(BatakRules.Default(BatakVariant.Ihaleli), seed, first); break;
                case "Esli": batak = new BatakGame(BatakRules.Default(BatakVariant.EsliIhale), seed, first); break;
                case "KozMaca": batak = new BatakGame(BatakRules.Default(BatakVariant.KozMaca), seed, first); break;
                case "King": king = new KingGame(new KingRules(), seed, first); break;
                default: king = new KingGame(new KingRules { QuickMode = true }, seed, first); break;
            }
            var names = seats.Select(s => s.Name).ToArray();
            var bots = seats.Select(s => s.IsBot).ToArray();
            for (int p = 0; p < 4; p++)
                if (Alive(p)) await seats[p].Conn.SendAsync(new Msg { t = "start", mode = mode, seat = p, names = names, bots = bots, dealer = first, msg = GetHashCode().ToString("x") });
            Log($"başladı {mode} insan={bots.Count(b => !b)}");

            try
            {
                while (true)
                {
                    await SendDeals();
                    await PlayHand();
                    bool over = batak != null ? batak.Phase == BatakPhase.MatchOver : king.Phase == KingPhase.MatchOver;
                    if (over) break;
                    if (!AnyHumanAlive) { Log("herkes ayrıldı, masa kapandı"); return; }
                    await WaitReady();
                    if (batak != null) batak.NextHand(); else king.NextHand();
                }
                await Broadcast(new Msg { t = "end" });
                Interlocked.Increment(ref TablesFinished);
                Log("bitti");
            }
            catch (Exception ex) { Log("HATA " + ex); await Broadcast(new Msg { t = "error", msg = "Masa hatası" }); }
            finally { foreach (var s in seats) if (s.Conn != null) s.Conn.Table = null; }
        }

        int HandNumber => batak != null ? batak.HandNumber : king.HandNumber;
        List<Card>[] Hands => batak != null ? batak.Hands : king.Hands;

        async Task SendDeals()
        {
            for (int p = 0; p < 4; p++)
                if (Alive(p))
                    await seats[p].Conn.SendAsync(new Msg { t = "deal", hand = HandNumber, seat = p, cards = Hands[p].Select(c => c.Id).ToArray() });
        }

        bool HandRunning => batak != null
            ? batak.Phase == BatakPhase.Bidding || batak.Phase == BatakPhase.ChoosingTrump || batak.Phase == BatakPhase.Playing
            : king.Phase == KingPhase.Choosing || king.Phase == KingPhase.Playing;

        int Current => batak != null ? batak.CurrentPlayer : king.CurrentPlayer;

        async Task PlayHand()
        {
            while (HandRunning)
            {
                int p = Current;
                Msg act = null;
                if (Alive(p)) act = await WaitHumanAction(p);
                if (act == null)
                {
                    if (AnyHumanAlive) await Task.Delay(BotDelayMs);
                    act = BotAction(p);
                }
                if (!TryApply(p, act, out string err))
                {
                    // insan geçersiz hamle gönderdiyse WaitHumanAction zaten eler; buraya bot hatası düşer
                    throw new Exception("Geçersiz bot hamlesi: " + err);
                }
                act.t = "act"; act.seat = p;
                await Broadcast(act);
            }
        }

        async Task<Msg> WaitHumanAction(int p)
        {
            var conn = seats[p].Conn;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(TurnSeconds));
            try
            {
                while (true)
                {
                    var m = await conn.Inbox.Reader.ReadAsync(cts.Token);
                    if (m.t != "act") continue;
                    if (Validate(p, m, out string err)) return new Msg { k = m.k, v = m.v, s = m.s };
                    await conn.SendAsync(new Msg { t = "error", msg = err });
                }
            }
            catch (OperationCanceledException) { Log($"süre doldu koltuk {p}"); return null; }
            catch (ChannelClosedException) { Log($"koltuk {p} ayrıldı, bot devraldı"); return null; }
        }

        async Task WaitReady()
        {
            var waiting = Enumerable.Range(0, 4).Where(Alive).ToList();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(ReadySeconds));
            var tasks = waiting.Select(async p =>
            {
                try
                {
                    while (true)
                    {
                        var m = await seats[p].Conn.Inbox.Reader.ReadAsync(cts.Token);
                        if (m.t == "ready") return;
                    }
                }
                catch { }
            });
            await Task.WhenAll(tasks);
        }

        // ------------------------------------------------------------ kurallar

        bool Validate(int p, Msg m, out string err)
        {
            err = "";
            try
            {
                if (batak != null)
                {
                    switch (m.k)
                    {
                        case "bid":
                            if (batak.Phase != BatakPhase.Bidding) { err = "İhale sırası değil"; return false; }
                            if (m.v >= 0 && (m.v < Math.Max(batak.Rules.MinBid, batak.HighBid + 1) || m.v > batak.Rules.MaxBid)) { err = "Geçersiz ihale"; return false; }
                            return true;
                        case "trump": return batak.Phase == BatakPhase.ChoosingTrump && m.v >= 0 && m.v < 4;
                        case "play": return m.v >= 0 && m.v < 52 && batak.LegalMoves(p).Contains(Card.FromId(m.v)) || Fail(out err, "Bu kart oynanamaz");
                    }
                }
                else
                {
                    switch (m.k)
                    {
                        case "contract":
                            if (king.Phase != KingPhase.Choosing) { err = "Seçim sırası değil"; return false; }
                            if (!Enum.IsDefined(typeof(KingContract), m.v) || !king.AvailableContracts(p).Contains((KingContract)m.v)) { err = "Bu oyun seçilemez"; return false; }
                            if ((KingContract)m.v == KingContract.Koz && (m.s < 0 || m.s > 3)) { err = "Koz rengi seçin"; return false; }
                            return true;
                        case "play": return m.v >= 0 && m.v < 52 && king.LegalMoves(p).Contains(Card.FromId(m.v)) || Fail(out err, "Bu kart oynanamaz");
                    }
                }
            }
            catch (Exception ex) { err = ex.Message; return false; }
            err = "Bilinmeyen hamle";
            return false;
        }

        static bool Fail(out string err, string e) { err = e; return false; }

        bool TryApply(int p, Msg m, out string err)
        {
            err = "";
            try
            {
                if (batak != null)
                {
                    if (m.k == "bid") batak.PlaceBid(p, m.v >= 0 ? m.v : (int?)null);
                    else if (m.k == "trump") batak.ChooseTrump(p, (Suit)m.v);
                    else batak.PlayCard(p, Card.FromId(m.v));
                }
                else
                {
                    if (m.k == "contract") king.ChooseContract(p, (KingContract)m.v, m.s >= 0 ? (Suit)m.s : (Suit?)null);
                    else king.PlayCard(p, Card.FromId(m.v));
                }
                return true;
            }
            catch (Exception ex) { err = ex.Message; return false; }
        }

        Msg BotAction(int p)
        {
            var persona = seats[p].Persona;
            if (batak != null)
            {
                switch (batak.Phase)
                {
                    case BatakPhase.Bidding: return new Msg { k = "bid", v = BatakBot.ChooseBid(batak, p, persona, BotLevel.Usta, rng) ?? -1 };
                    case BatakPhase.ChoosingTrump: return new Msg { k = "trump", v = (int)BatakBot.BestTrump(batak.Hands[p]) };
                    default: return new Msg { k = "play", v = BatakBot.ChooseCard(batak, p, BotLevel.Usta, rng).Id };
                }
            }
            if (king.Phase == KingPhase.Choosing)
            {
                KingBot.ChooseContract(king, p, BotLevel.Usta, rng, out var c, out var t);
                return new Msg { k = "contract", v = (int)c, s = t.HasValue ? (int)t.Value : -1 };
            }
            return new Msg { k = "play", v = KingBot.ChooseCard(king, p, BotLevel.Usta, rng).Id };
        }

        void Log(string s)
        {
            if (Program.Quiet) return;
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] masa {GetHashCode():x}: {s}");
        }
    }
}
