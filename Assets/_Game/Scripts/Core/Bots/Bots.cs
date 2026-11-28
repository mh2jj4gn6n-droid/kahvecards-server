using System;
using System.Collections.Generic;
using System.Linq;
using KahveCards.Core.Batak;
using KahveCards.Core.King;

namespace KahveCards.Core.Bots
{
    public enum BotLevel { Cirak, Usta, Efsane } // Kolay / Orta / Zor

    /// <summary>
    /// Kahvehane karakteri: her botun oyun tarzı ve repliği farklı.
    /// Risk: ihalede ne kadar cesur (−1 temkinli … +1 gözü kara).
    /// </summary>
    public class BotPersona
    {
        public string Name;
        public float Risk;
        public string[] Quips;

        public static readonly BotPersona[] All =
        {
            new BotPersona { Name = "Hasan Amca", Risk = 0.6f, Quips = new[] { "Çay söyleyin, bu el benim!", "Gençler, izleyin ve öğrenin.", "Bu kartı görmediniz sayın." } },
            new BotPersona { Name = "Nuri Hoca", Risk = -0.6f, Quips = new[] { "Hesap kitap, evladım.", "Acele işe şeytan karışır.", "Bu el ders niteliğinde." } },
            new BotPersona { Name = "Kasap Rıza", Risk = 0.9f, Quips = new[] { "Ya hep ya hiç!", "Kozu kesiyorum!", "Batarsak beraber batarız." } },
            new BotPersona { Name = "Taksici Cemil", Risk = 0.2f, Quips = new[] { "Kestirmeden gidiyoruz.", "Yol bende, el bende.", "Az kaldı, sıkı tutunun." } },
            new BotPersona { Name = "Muhtar Sabri", Risk = 0.0f, Quips = new[] { "Mahallede bu eli konuşurlar.", "Adil olalım, sıra kimde?", "Mühür bende!" } },
            new BotPersona { Name = "Ece", Risk = 0.3f, Quips = new[] { "İstatistik benden yana.", "Olasılık %73, bence oynarım.", "Abiler, kusura bakmayın." } },
        };
    }

    public static class BatakBot
    {
        /// <summary>Elin kaç el alacağını tahmin eder (koz rengi verilirse).</summary>
        public static float EstimateTricks(List<Card> hand, Suit trump)
        {
            float t = 0;
            foreach (Suit s in Enum.GetValues(typeof(Suit)))
            {
                var cards = hand.Where(c => c.Suit == s).OrderByDescending(c => c.Rank).ToList();
                int len = cards.Count;
                if (s == trump)
                {
                    t += cards.Count(c => c.Rank >= Rank.Papaz) * 0.95f;
                    t += Math.Max(0, len - 3) * 0.85f;
                    if (cards.Any(c => c.Rank == Rank.Kiz) && len >= 3) t += 0.5f;
                }
                else
                {
                    if (len >= 1 && cards[0].Rank == Rank.As) t += 0.95f;
                    if (cards.Any(c => c.Rank == Rank.Papaz) && len >= 2) t += 0.65f;
                    if (cards.Any(c => c.Rank == Rank.Kiz) && len >= 3) t += 0.3f;
                    if (len <= 1) t += 0.4f; // kesme şansı
                }
            }
            return t;
        }

        public static Suit BestTrump(List<Card> hand)
        {
            return ((Suit[])Enum.GetValues(typeof(Suit)))
                .OrderByDescending(s => EstimateTricks(hand, s))
                .First();
        }

        public static int? ChooseBid(BatakGame g, int me, BotPersona persona, BotLevel level, Random rng)
        {
            var hand = g.Hands[me];
            float est = EstimateTricks(hand, BestTrump(hand));
            if (g.IsTeamGame) est += 3.0f;               // ortaktan beklenen katkı
            est += persona.Risk * 0.8f;
            if (level == BotLevel.Cirak) est += (float)(rng.NextDouble() * 2 - 1);

            int maxWilling = (int)Math.Floor(est);
            int min = Math.Max(g.Rules.MinBid, g.HighBid + 1);
            // Eşlide ortak zaten ihaledeyse ortağı geçme
            if (g.IsTeamGame && g.Bidder == Seats.Partner(me) && maxWilling < g.HighBid + 2) return null;
            if (maxWilling >= min) return min;
            return null;
        }

        public static Card ChooseCard(BatakGame g, int me, BotLevel level, Random rng)
        {
            var legal = g.LegalMoves(me);
            if (legal.Count == 1) return legal[0];
            if (level == BotLevel.Cirak && rng.NextDouble() < 0.25) return legal[rng.Next(legal.Count)];

            var trick = g.CurrentTrick;
            Suit? trump = g.Trump;

            bool onMyTeam(int p) => p == me || (g.IsTeamGame && p == Seats.Partner(me));
            bool iNeedTricks = me == g.Bidder || (g.IsTeamGame && Seats.Team(me) == Seats.Team(g.Bidder)) || g.TricksTaken[me] == 0;

            if (trick.IsEmpty)
            {
                // As'larla başla, yoksa en uzun koz dışı renkten küçük
                var aces = legal.Where(c => c.Rank == Rank.As && c.Suit != trump).ToList();
                if (aces.Count > 0) return aces[0];
                if (me == g.Bidder && trump.HasValue)
                {
                    var tr = legal.Where(c => c.Suit == trump.Value).OrderByDescending(c => c.Rank).ToList();
                    if (tr.Count >= 3) return tr[0]; // kozları topla
                }
                return legal.OrderBy(c => c.Rank).First();
            }

            var win = trick.CurrentWinner(trump);
            var winners = legal.Where(c => Trick.Beats(c, win.Card, trick.LedSuit, trump)).OrderBy(c => c.Rank).ToList();
            bool lastToPlay = trick.Cards.Count == 3;

            if (onMyTeam(win.Player) && (lastToPlay || win.Card.Rank >= Rank.Papaz))
                return Lowest(legal, trump);

            if (winners.Count > 0 && (iNeedTricks || level == BotLevel.Efsane))
                return lastToPlay ? winners[0] : winners.Last();

            return Lowest(legal, trump);
        }

        static Card Lowest(List<Card> legal, Suit? trump)
        {
            return legal.OrderBy(c => trump.HasValue && c.Suit == trump.Value ? 1 : 0).ThenBy(c => c.Rank).First();
        }
    }

    public static class KingBot
    {
        public static void ChooseContract(KingGame g, int me, BotLevel level, Random rng, out KingContract contract, out Suit? trump)
        {
            var hand = g.Hands[me];
            var options = g.AvailableContracts(me);
            trump = null;

            Suit best = BatakBot.BestTrump(hand);
            float kozEst = BatakBot.EstimateTricks(hand, best);

            if (options.Contains(KingContract.Koz) && (kozEst >= 4.5f || options.Count == 1))
            {
                contract = KingContract.Koz; trump = best; return;
            }

            // En az zarar beklenen cezayı seç
            float bestRisk = float.MaxValue;
            contract = options[0];
            foreach (var c in options)
            {
                if (c == KingContract.Koz) continue;
                float risk = CezaRisk(hand, c) + (level == BotLevel.Cirak ? (float)rng.NextDouble() * 80 : 0);
                if (risk < bestRisk) { bestRisk = risk; contract = c; }
            }
            if (contract == KingContract.Koz) trump = best;
        }

        /// <summary>Kabaca beklenen ceza puanı (pozitif = kötü).</summary>
        static float CezaRisk(List<Card> hand, KingContract c)
        {
            float high = hand.Count(x => x.Rank >= Rank.Vale);
            int hearts = hand.Count(x => x.Suit == Suit.Kupa);
            switch (c)
            {
                case KingContract.ElAlmaz: return high * 30;
                case KingContract.KupaAlmaz: return hearts * 25 + hand.Count(x => x.Suit == Suit.Kupa && x.Rank >= Rank.Vale) * 30;
                case KingContract.ErkekAlmaz: return hand.Count(KingScoring.IsErkek) * 45;
                case KingContract.KizAlmaz: return hand.Count(KingScoring.IsKiz) * 80;
                case KingContract.Rifki: return hand.Any(KingScoring.IsRifki) ? (hearts <= 3 ? 260 : 120) : 60;
                case KingContract.SonIki: return hand.Count(x => x.Rank >= Rank.Papaz) * 35;
            }
            return 0;
        }

        public static Card ChooseCard(KingGame g, int me, BotLevel level, Random rng)
        {
            var legal = g.LegalMoves(me);
            if (legal.Count == 1) return legal[0];
            if (level == BotLevel.Cirak && rng.NextDouble() < 0.25) return legal[rng.Next(legal.Count)];

            var trick = g.CurrentTrick;

            if (g.Contract == KingContract.Koz)
            {
                if (trick.IsEmpty) return legal.OrderByDescending(c => c.Rank).First();
                var w = trick.CurrentWinner(g.Trump);
                var winners = legal.Where(c => Trick.Beats(c, w.Card, trick.LedSuit, g.Trump)).OrderBy(c => c.Rank).ToList();
                if (winners.Count > 0) return winners[0];
                return legal.OrderBy(c => c.Rank).First();
            }

            // Ceza oyunları: eli almamaya çalış, rengin yoksa tehlikeli kartı at
            if (trick.IsEmpty) return legal.OrderBy(c => c.Rank).First();

            var cur = trick.CurrentWinner(null);
            var losers = legal.Where(c => !Trick.Beats(c, cur.Card, trick.LedSuit, null)).ToList();
            bool following = legal.Any(c => c.Suit == trick.LedSuit);

            if (!following)
                return legal.OrderByDescending(c => Danger(g.Contract, c)).ThenByDescending(c => c.Rank).First();
            if (losers.Count > 0)
                return losers.OrderByDescending(c => c.Rank).First(); // alt kalan en büyük kart
            // Mecbur alacağım: son oynayansam en büyüğü, değilse en küçüğü
            return trick.Cards.Count == 3 ? legal.OrderByDescending(c => c.Rank).First() : legal.OrderBy(c => c.Rank).First();
        }

        static int Danger(KingContract c, Card x)
        {
            switch (c)
            {
                case KingContract.Rifki: return KingScoring.IsRifki(x) ? 100 : (x.Suit == Suit.Kupa ? (int)x.Rank : (int)x.Rank / 2);
                case KingContract.KizAlmaz: return KingScoring.IsKiz(x) ? 100 : (int)x.Rank;
                case KingContract.ErkekAlmaz: return KingScoring.IsErkek(x) ? 100 : (int)x.Rank;
                case KingContract.KupaAlmaz: return x.Suit == Suit.Kupa ? 50 + (int)x.Rank : (int)x.Rank;
                default: return (int)x.Rank;
            }
        }
    }
}
