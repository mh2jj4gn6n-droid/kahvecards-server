using System.Net.WebSockets;
using System.Text;
using KahveCards.Core;
using KahveCards.Core.Batak;
using KahveCards.Core.Bots;
using KahveCards.Core.King;

namespace KahveCards.Server
{
    /// <summary>
    /// Uçtan uca test: sunucuyu açar, gerçek WebSocket ile bağlanan "bot istemciler" Unity istemcisinin yaptığını
    /// yapar (sadece kendi elini bilen ayna motor + rakip hamleleri PlayCardTrusted). Aynı masadaki istemcilerin
    /// puanları birebir tutmalı, her maç bitmeli. Ayrıca yarıda kopan oyuncunun yerine botun geçtiği denenir.
    /// </summary>
    public static class SelfTest
    {
        public static async Task<int> Run()
        {
            Program.Quiet = true;
            Table.BotDelayMs = 0; Table.TurnSeconds = 5; Table.ReadySeconds = 3; Lobby.WaitSeconds = 1.5f;
            var app = Program.BuildApp(new string[0], "5099");
            await app.StartAsync();
            var url = new Uri("ws://127.0.0.1:5099/ws");
            int fails = 0;
            try
            {
                foreach (var mode in Modes.All)
                {
                    // aynı moda 2 insan aynı anda → aynı masaya (2 bot ile)
                    var a = new MirrorClient("A-" + mode, mode); var b = new MirrorClient("B-" + mode, mode);
                    var ta = a.Play(url); var tb = b.Play(url);
                    await Task.WhenAll(ta, tb);
                    string r = Compare(a, b);
                    Console.WriteLine($"{mode,-10} {(r == null ? "GEÇTİ" : "HATA: " + r)}  el={a.HandsPlayed} puan={string.Join(",", a.FinalScores)}");
                    if (r != null) fails++;
                }
                // kopma testi: biri 3. elde ayrılır, diğeri maçı bitirmeli
                var c = new MirrorClient("C", "Ihaleli"); var d = new MirrorClient("D", "Ihaleli") { DropAfterHands = 2 };
                await Task.WhenAll(c.Play(url), d.Play(url));
                bool ok = c.Ended && c.Error == null && d.Dropped;
                Console.WriteLine($"Kopma     {(ok ? "GEÇTİ" : "HATA: " + (c.Error ?? "bitmedi"))}  el={c.HandsPlayed}");
                if (!ok) fails++;
            }
            finally { await app.StopAsync(); }
            Console.WriteLine(fails == 0 ? "SELFTEST_OK" : $"SELFTEST_FAIL {fails}");
            return fails == 0 ? 0 : 1;
        }

        static string Compare(MirrorClient a, MirrorClient b)
        {
            if (a.Error != null) return a.Name + ": " + a.Error;
            if (b.Error != null) return b.Name + ": " + b.Error;
            if (!a.Ended || !b.Ended) return "maç bitmedi";
            if (a.TableId != b.TableId) return "farklı masalara düştüler (eşleştirme)";
            if (a.ServerSeat == b.ServerSeat) return "aynı koltuk";
            // puanları sunucu koltuğuna çevir ve karşılaştır
            for (int s = 0; s < 4; s++)
                if (a.FinalScores[(s - a.ServerSeat + 4) % 4] != b.FinalScores[(s - b.ServerSeat + 4) % 4]) return $"puan farkı koltuk {s}";
            return null;
        }
    }

    /// <summary>Unity istemcisiyle aynı mantık: kendi koltuğu 0, diğerleri döndürülmüş.</summary>
    public sealed class MirrorClient
    {
        public readonly string Name, Mode;
        public int ServerSeat = -1, HandsPlayed, DropAfterHands = -1;
        public int[] FinalScores = new int[4];
        public bool Ended, Dropped;
        public string Error, TableId;
        BatakGame batak; KingGame king;
        int firstDealer;
        readonly Random rng = new Random();
        readonly Queue<Msg> pendingDeals = new Queue<Msg>();
        ClientWebSocket ws;

        public MirrorClient(string name, string mode) { Name = name; Mode = mode; }

        int L(int serverSeat) => (serverSeat - ServerSeat + 4) % 4;

        public async Task Play(Uri url)
        {
            ws = new ClientWebSocket();
            var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
            try
            {
                await ws.ConnectAsync(url, timeout.Token);
                await Send(new Msg { t = "hello", name = Name });
                await Send(new Msg { t = "queue", mode = Mode });
                var buf = new byte[65536];
                while (!Ended && ws.State == WebSocketState.Open)
                {
                    var r = await ws.ReceiveAsync(buf, timeout.Token);
                    if (r.MessageType == WebSocketMessageType.Close) break;
                    var m = Msg.Parse(Encoding.UTF8.GetString(buf, 0, r.Count));
                    await OnMsg(m);
                    if (Dropped) { ws.Abort(); return; }
                }
                if (!Ended && Error == null) Error = "bağlantı kapandı";
            }
            catch (Exception ex) { if (!Dropped) Error ??= ex.GetType().Name + ": " + ex.Message; }
        }

        Task Send(Msg m) => ws.SendAsync(Encoding.UTF8.GetBytes(m.ToJson()), WebSocketMessageType.Text, true, CancellationToken.None);

        async Task OnMsg(Msg m)
        {
            switch (m.t)
            {
                case "start": ServerSeat = m.seat; firstDealer = m.dealer; TableId = m.msg; break;
                case "deal":
                    var mine = m.cards.Select(Card.FromId).ToList();
                    if (batak == null && king == null)
                    {
                        Func<int, List<Card>[]> src = hn => HiddenHands.Build(0, mine);
                        switch (Mode)
                        {
                            case "Ihaleli": BatakGame.PendingHandSource = src; batak = new BatakGame(BatakRules.Default(BatakVariant.Ihaleli), 1, L(firstDealer)); break;
                            case "Esli": BatakGame.PendingHandSource = src; batak = new BatakGame(BatakRules.Default(BatakVariant.EsliIhale), 1, L(firstDealer)); break;
                            case "KozMaca": BatakGame.PendingHandSource = src; batak = new BatakGame(BatakRules.Default(BatakVariant.KozMaca), 1, L(firstDealer)); break;
                            case "King": KingGame.PendingHandSource = src; king = new KingGame(new KingRules(), 1, L(firstDealer)); break;
                            default: KingGame.PendingHandSource = src; king = new KingGame(new KingRules { QuickMode = true }, 1, L(firstDealer)); break;
                        }
                    }
                    else
                    {
                        if (batak != null) { batak.HandSource = hn => HiddenHands.Build(0, mine); batak.NextHand(); }
                        else { king.HandSource = hn => HiddenHands.Build(0, mine); king.NextHand(); }
                    }
                    await ActIfMyTurn();
                    break;
                case "act":
                    Apply(L(m.seat), m);
                    if (HandOver)
                    {
                        HandsPlayed++;
                        if (DropAfterHands >= 0 && HandsPlayed >= DropAfterHands) { Dropped = true; return; }
                        if (!MatchOver) await Send(new Msg { t = "ready" });
                    }
                    else await ActIfMyTurn();
                    break;
                case "end":
                    Ended = true;
                    if (!MatchOver) Error = "sunucu bitti dedi ama ayna bitmedi";
                    FinalScores = (int[])(batak != null ? batak.Scores : king.Scores).Clone();
                    break;
                case "error": Error = "sunucu: " + m.msg; break;
            }
        }

        bool MatchOver => batak != null ? batak.Phase == BatakPhase.MatchOver : king.Phase == KingPhase.MatchOver;
        bool HandOver => batak != null ? batak.Phase == BatakPhase.HandOver || batak.Phase == BatakPhase.MatchOver
                                       : king.Phase == KingPhase.HandOver || king.Phase == KingPhase.MatchOver;

        void Apply(int lp, Msg m)
        {
            if (batak != null)
            {
                if (m.k == "bid") batak.PlaceBid(lp, m.v >= 0 ? m.v : (int?)null);
                else if (m.k == "trump") batak.ChooseTrump(lp, (Suit)m.v);
                else if (lp == 0) batak.PlayCard(0, Card.FromId(m.v)); else batak.PlayCardTrusted(lp, Card.FromId(m.v));
            }
            else
            {
                if (m.k == "contract") king.ChooseContract(lp, (KingContract)m.v, m.s >= 0 ? (Suit)m.s : (Suit?)null);
                else if (lp == 0) king.PlayCard(0, Card.FromId(m.v)); else king.PlayCardTrusted(lp, Card.FromId(m.v));
            }
        }

        async Task ActIfMyTurn()
        {
            if (batak != null)
            {
                if (batak.CurrentPlayer != 0) return;
                switch (batak.Phase)
                {
                    case BatakPhase.Bidding: await Send(new Msg { t = "act", k = "bid", v = BatakBot.ChooseBid(batak, 0, BotPersona.All[1], BotLevel.Usta, rng) ?? -1 }); break;
                    case BatakPhase.ChoosingTrump: await Send(new Msg { t = "act", k = "trump", v = (int)BatakBot.BestTrump(batak.Hands[0]) }); break;
                    case BatakPhase.Playing: await Send(new Msg { t = "act", k = "play", v = BatakBot.ChooseCard(batak, 0, BotLevel.Usta, rng).Id }); break;
                }
            }
            else
            {
                if (king.CurrentPlayer != 0) return;
                if (king.Phase == KingPhase.Choosing)
                {
                    KingBot.ChooseContract(king, 0, BotLevel.Usta, rng, out var c, out var t);
                    await Send(new Msg { t = "act", k = "contract", v = (int)c, s = t.HasValue ? (int)t.Value : -1 });
                }
                else if (king.Phase == KingPhase.Playing)
                    await Send(new Msg { t = "act", k = "play", v = KingBot.ChooseCard(king, 0, BotLevel.Usta, rng).Id });
            }
        }
    }
}
