using System;
using System.Collections.Generic;
using System.Linq;

namespace KahveCards.Core.Batak
{
    public enum BatakVariant { Ihaleli, EsliIhale, KozMaca }

    public enum BatakPhase { Bidding, ChoosingTrump, Playing, HandOver, MatchOver }

    /// <summary>Oyuncunun menüden değiştirebileceği kurallar ("şehir kuralları").</summary>
    [Serializable]
    public class BatakRules
    {
        public BatakVariant Variant = BatakVariant.Ihaleli;
        public int MinBid = 5;                 // Eşli ihalede genelde 7
        public int MaxBid = 13;
        public bool MustOvertake = true;        // Yükseltme zorunlu
        public bool MustTrumpWhenVoid = true;   // Renk yoksa koz atmak zorunlu
        public bool MustOvertrump = true;       // Yerde koz varsa daha büyük koz zorunlu
        public bool TrumpLeadNeedsBreak = true; // Koz açılmadan koz ile başlanamaz
        public int HandsPerMatch = 11;          // Maç kaç el sürer (Hızlı mod: 5)

        public static BatakRules Default(BatakVariant v)
        {
            var r = new BatakRules { Variant = v };
            if (v == BatakVariant.EsliIhale) r.MinBid = 7;
            return r;
        }
    }

    [Serializable]
    public class BatakHandResult
    {
        public int Bidder;
        public int Bid;
        public Suit Trump;
        public int[] Tricks = new int[4];
        public int[] Delta = new int[4];   // Bu elde kazanılan/kaybedilen puan
        public bool BidderMade;
    }

    /// <summary>
    /// Batak durum makinesi. UI ve sunucu sadece şu metotları çağırır:
    /// PlaceBid / ChooseTrump / PlayCard / NextHand. Sıra CurrentPlayer'da.
    /// </summary>
    [Serializable]
    public class BatakGame
    {
        public readonly BatakRules Rules;
        public BatakPhase Phase { get; private set; }
        public int Dealer { get; private set; }
        public int CurrentPlayer { get; private set; }
        public int HandNumber { get; private set; }

        public List<Card>[] Hands { get; private set; }
        public int[] TricksTaken { get; private set; } = new int[4];
        public int[] Scores { get; private set; } = new int[4];
        public Trick CurrentTrick { get; private set; }
        public Trick LastTrick { get; private set; }
        public Suit? Trump { get; private set; }
        public bool TrumpBroken { get; private set; }

        // İhale
        public int Bidder { get; private set; } = -1;
        public int HighBid { get; private set; }
        public int?[] Bids { get; private set; } = new int?[4];  // null = henüz konuşmadı
        readonly bool[] passed = new bool[4];

        public readonly List<BatakHandResult> History = new List<BatakHandResult>();
        public event Action<string> OnLog;

        readonly int baseSeed;

        /// <summary>Online: elleri sunucudan gelen dağıtımla kur (el numarası → 4 el). Boşsa seed ile dağıtılır.</summary>
        [ThreadStatic] public static Func<int, List<Card>[]> PendingHandSource;
        public Func<int, List<Card>[]> HandSource;

        public BatakGame(BatakRules rules, int seed, int dealer = 0)
        {
            Rules = rules ?? BatakRules.Default(BatakVariant.Ihaleli);
            baseSeed = seed;
            Dealer = dealer;
            HandSource = PendingHandSource; PendingHandSource = null;
            StartHand();
        }

        public bool IsTeamGame => Rules.Variant == BatakVariant.EsliIhale;

        void Log(string s) { OnLog?.Invoke(s); }

        void StartHand()
        {
            HandNumber++;
            Hands = HandSource != null ? HandSource(HandNumber) : Deck.Deal(unchecked(baseSeed * 31 + HandNumber));
            TricksTaken = new int[4];
            Trump = null; TrumpBroken = false;
            Bidder = -1; HighBid = 0;
            Bids = new int?[4];
            for (int i = 0; i < 4; i++) passed[i] = false;
            LastTrick = null;

            if (Rules.Variant == BatakVariant.KozMaca)
            {
                Trump = Suit.Maca;
                Phase = BatakPhase.Playing;
                CurrentPlayer = Seats.Next(Dealer);
                CurrentTrick = new Trick(CurrentPlayer);
            }
            else
            {
                Phase = BatakPhase.Bidding;
                CurrentPlayer = Seats.Next(Dealer);
            }
        }

        // ---------------- İHALE ----------------

        /// <summary>bid = null ise "pas".</summary>
        public void PlaceBid(int player, int? bid)
        {
            Require(BatakPhase.Bidding, player);
            if (bid.HasValue)
            {
                int min = Math.Max(Rules.MinBid, HighBid + 1);
                if (bid.Value < min || bid.Value > Rules.MaxBid)
                    throw new GameException($"İhale {min}-{Rules.MaxBid} arası olmalı");
                HighBid = bid.Value; Bidder = player;
                Log($"Oyuncu {player}: {bid.Value}");
            }
            else
            {
                passed[player] = true;
                Log($"Oyuncu {player}: pas");
            }
            Bids[player] = bid ?? 0;

            int active = passed.Count(p => !p);
            if (active == 0)
            {
                // Herkes pas: ihale dağıtıcıya en düşük değerle kalır
                Bidder = Dealer; HighBid = Rules.MinBid;
                EndBidding();
                return;
            }
            if (active == 1 && Bidder >= 0 && !passed[Bidder])
            {
                EndBidding();
                return;
            }
            if (HighBid == Rules.MaxBid) { EndBidding(); return; }

            // Sıradaki pas dememiş oyuncu
            int next = Seats.Next(player);
            while (passed[next]) next = Seats.Next(next);
            // Tek aktif oyuncu kaldı ama henüz ihale vermediyse o da konuşur
            CurrentPlayer = next;
        }

        void EndBidding()
        {
            Phase = BatakPhase.ChoosingTrump;
            CurrentPlayer = Bidder;
            Log($"İhale oyuncu {Bidder}'de: {HighBid}");
        }

        public void ChooseTrump(int player, Suit trump)
        {
            Require(BatakPhase.ChoosingTrump, player);
            Trump = trump;
            Phase = BatakPhase.Playing;
            CurrentPlayer = Bidder;
            CurrentTrick = new Trick(Bidder);
            Log($"Koz: {trump}");
        }

        // ---------------- OYUN ----------------

        public List<Card> LegalMoves(int player)
        {
            if (Phase != BatakPhase.Playing || player != CurrentPlayer) return new List<Card>();
            return BatakLegal.Compute(Hands[player], CurrentTrick, Trump, TrumpBroken, Rules);
        }

        /// <summary>
        /// Online: başka bir oyuncunun (sunucunun doğruladığı) hamlesi. Bu istemci o oyuncunun elini bilmediği için
        /// kural kontrolü yapılmaz; kart gizli elde yoksa takasla yerleştirilir.
        /// </summary>
        public void PlayCardTrusted(int player, Card card)
        {
            HiddenHands.EnsureInHand(Hands, player, card);
            trusted = true;
            try { PlayCard(player, card); } finally { trusted = false; }
        }
        bool trusted;

        public void PlayCard(int player, Card card)
        {
            Require(BatakPhase.Playing, player);
            if (!trusted && !LegalMoves(player).Contains(card))
                throw new GameException($"{card} oynanamaz");

            Hands[player].Remove(card);
            CurrentTrick.Cards.Add(new PlayedCard(player, card));
            if (Trump.HasValue && card.Suit == Trump.Value) TrumpBroken = true;

            if (!CurrentTrick.IsComplete())
            {
                CurrentPlayer = Seats.Next(player);
                return;
            }

            int winner = CurrentTrick.CurrentWinner(Trump).Player;
            TricksTaken[winner]++;
            LastTrick = CurrentTrick;

            if (Hands[0].Count == 0) { FinishHand(); return; }

            CurrentTrick = new Trick(winner);
            CurrentPlayer = winner;
        }

        void FinishHand()
        {
            var r = new BatakHandResult
            {
                Bidder = Bidder, Bid = HighBid, Trump = Trump ?? Suit.Maca,
                Tricks = (int[])TricksTaken.Clone()
            };

            if (Rules.Variant == BatakVariant.KozMaca)
            {
                for (int p = 0; p < 4; p++) r.Delta[p] = TricksTaken[p];
            }
            else if (!IsTeamGame)
            {
                for (int p = 0; p < 4; p++)
                {
                    int t = TricksTaken[p];
                    if (p == Bidder)
                    {
                        r.BidderMade = t >= HighBid;
                        r.Delta[p] = r.BidderMade ? t : -HighBid;
                    }
                    else r.Delta[p] = t > 0 ? t : -HighBid; // Hiç el alamayan batar
                }
            }
            else
            {
                int bt = Seats.Team(Bidder);
                int[] teamTricks = new int[2];
                for (int p = 0; p < 4; p++) teamTricks[Seats.Team(p)] += TricksTaken[p];
                r.BidderMade = teamTricks[bt] >= HighBid;
                for (int p = 0; p < 4; p++)
                {
                    int team = Seats.Team(p);
                    int t = teamTricks[team];
                    if (team == bt) r.Delta[p] = r.BidderMade ? t : -HighBid;
                    else r.Delta[p] = t > 0 ? t : -HighBid;
                }
            }

            for (int p = 0; p < 4; p++) Scores[p] += r.Delta[p];
            History.Add(r);
            Phase = HandNumber >= Rules.HandsPerMatch ? BatakPhase.MatchOver : BatakPhase.HandOver;
        }

        public void NextHand()
        {
            if (Phase != BatakPhase.HandOver) throw new GameException("El bitmedi");
            Dealer = Seats.Next(Dealer);
            StartHand();
        }

        /// <summary>Maç sonu kazanan (eşlide takımın ilk oyuncusu döner).</summary>
        public int Leader()
        {
            int best = 0;
            for (int p = 1; p < 4; p++) if (Scores[p] > Scores[best]) best = p;
            return best;
        }

        void Require(BatakPhase phase, int player)
        {
            if (Phase != phase) throw new GameException($"Şu an {Phase} aşamasında");
            if (player != CurrentPlayer) throw new GameException("Sıra sizde değil");
        }
    }

    public static class BatakLegal
    {
        public static List<Card> Compute(List<Card> hand, Trick trick, Suit? trump, bool trumpBroken, BatakRules rules)
        {
            if (trick.IsEmpty)
            {
                if (rules.TrumpLeadNeedsBreak && trump.HasValue && !trumpBroken)
                {
                    var nonTrump = hand.Where(c => c.Suit != trump.Value).ToList();
                    if (nonTrump.Count > 0) return nonTrump;
                }
                return new List<Card>(hand);
            }

            Suit led = trick.LedSuit;
            var winner = trick.CurrentWinner(trump).Card;
            var follow = hand.Where(c => c.Suit == led).ToList();

            if (follow.Count > 0)
            {
                bool trumpedOver = trump.HasValue && led != trump.Value && winner.Suit == trump.Value;
                if (rules.MustOvertake && !trumpedOver)
                {
                    var higher = follow.Where(c => c.Rank > winner.Rank).ToList();
                    if (higher.Count > 0) return higher;
                }
                return follow;
            }

            if (trump.HasValue && rules.MustTrumpWhenVoid)
            {
                var trumps = hand.Where(c => c.Suit == trump.Value).ToList();
                if (trumps.Count > 0)
                {
                    if (rules.MustOvertrump && winner.Suit == trump.Value)
                    {
                        var over = trumps.Where(c => c.Rank > winner.Rank).ToList();
                        if (over.Count > 0) return over;
                    }
                    return trumps;
                }
            }
            return new List<Card>(hand);
        }
    }
}
