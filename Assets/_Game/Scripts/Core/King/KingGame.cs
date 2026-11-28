using System;
using System.Collections.Generic;
using System.Linq;

namespace KahveCards.Core.King
{
    public enum KingContract
    {
        ElAlmaz, KupaAlmaz, ErkekAlmaz, KizAlmaz, Rifki, SonIki, // cezalar
        Koz                                                   // koz (renk ayrıca seçilir)
    }

    public enum KingPhase { Choosing, Playing, HandOver, MatchOver }

    [Serializable]
    public class KingRules
    {
        public int KozPerPlayer = 2;        // Her oyuncu 2 koz
        public int CezaPerPlayer = 3;       // Her oyuncu 3 ceza
        public int MaxPlaysPerCeza = 2;     // Her ceza oyunda en fazla 2 kez
        public bool ForcedDiscard = true;   // Rengin yoksa ceza kartını atmak zorunlu (rıfkı, kız, erkek)
        public bool MustTrumpWhenVoid = true;
        public bool MustOvertake = false;   // King'de yükseltme genelde serbest
        public bool QuickMode = false;      // Hızlı King: her oyuncu 1 koz + 1 ceza (8 el)

        public int TotalHands => 4 * (QuickMode ? 2 : KozPerPlayer + CezaPerPlayer);
        public int KozQuota => QuickMode ? 1 : KozPerPlayer;
        public int CezaQuota => QuickMode ? 1 : CezaPerPlayer;
    }

    public static class KingScoring
    {
        public const int KozPerTrick = 50;
        public const int ElAlmazPerTrick = -50;
        public const int KupaPerHeart = -30;
        public const int ErkekPerCard = -60;   // Papaz ve Vale
        public const int KizPerCard = -100;
        public const int RifkiValue = -320;
        public const int SonIkiPerTrick = -180;

        public static bool IsCeza(KingContract c) => c != KingContract.Koz;

        public static string Name(KingContract c)
        {
            switch (c)
            {
                case KingContract.ElAlmaz: return "El Almaz";
                case KingContract.KupaAlmaz: return "Kupa Almaz";
                case KingContract.ErkekAlmaz: return "Erkek Almaz";
                case KingContract.KizAlmaz: return "Kız Almaz";
                case KingContract.Rifki: return "Rıfkı";
                case KingContract.SonIki: return "Son İki";
                default: return "Koz";
            }
        }

        public static bool IsRifki(Card c) => c.Suit == Suit.Kupa && c.Rank == Rank.Papaz;
        public static bool IsErkek(Card c) => c.Rank == Rank.Papaz || c.Rank == Rank.Vale;
        public static bool IsKiz(Card c) => c.Rank == Rank.Kiz;

        /// <summary>Alınan bir elin bu kontrattaki puanı.</summary>
        public static int ScoreTrick(KingContract c, Trick t, int trickIndex)
        {
            var cards = t.Cards.Select(x => x.Card).ToList();
            switch (c)
            {
                case KingContract.Koz: return KozPerTrick;
                case KingContract.ElAlmaz: return ElAlmazPerTrick;
                case KingContract.KupaAlmaz: return cards.Count(x => x.Suit == Suit.Kupa) * KupaPerHeart;
                case KingContract.ErkekAlmaz: return cards.Count(IsErkek) * ErkekPerCard;
                case KingContract.KizAlmaz: return cards.Count(IsKiz) * KizPerCard;
                case KingContract.Rifki: return cards.Any(IsRifki) ? RifkiValue : 0;
                case KingContract.SonIki: return trickIndex >= 11 ? SonIkiPerTrick : 0;
            }
            return 0;
        }
    }

    [Serializable]
    public class KingHandResult
    {
        public int Chooser;
        public KingContract Contract;
        public Suit? Trump;
        public int[] Delta = new int[4];
    }

    /// <summary>
    /// King durum makinesi: ChooseContract → PlayCard ... → NextHand.
    /// Seçim sırası dağıtıcıdan sonra gelen oyuncudadır ve her elde döner.
    /// </summary>
    [Serializable]
    public class KingGame
    {
        public readonly KingRules Rules;
        public KingPhase Phase { get; private set; }
        public int HandNumber { get; private set; }
        public int Chooser { get; private set; }
        public int CurrentPlayer { get; private set; }
        public KingContract Contract { get; private set; }
        public Suit? Trump { get; private set; }

        public List<Card>[] Hands { get; private set; }
        public Trick CurrentTrick { get; private set; }
        public Trick LastTrick { get; private set; }
        public int TrickIndex { get; private set; }
        public int[] Scores { get; private set; } = new int[4];
        public int[] HandScores { get; private set; } = new int[4];

        public readonly int[] KozLeft = new int[4];
        public readonly int[] CezaLeft = new int[4];
        public readonly Dictionary<KingContract, int> CezaPlayed = new Dictionary<KingContract, int>();
        public readonly List<KingHandResult> History = new List<KingHandResult>();

        bool heartsBroken, trumpBroken;
        int penaltiesTaken; // erken bitiş için
        readonly int baseSeed;

        /// <summary>Online: elleri sunucudan gelen dağıtımla kur (el numarası → 4 el). Boşsa seed ile dağıtılır.</summary>
        [ThreadStatic] public static Func<int, List<Card>[]> PendingHandSource;
        public Func<int, List<Card>[]> HandSource;

        public KingGame(KingRules rules, int seed, int firstChooser = 0)
        {
            Rules = rules ?? new KingRules();
            baseSeed = seed;
            for (int p = 0; p < 4; p++) { KozLeft[p] = Rules.KozQuota; CezaLeft[p] = Rules.CezaQuota; }
            foreach (KingContract c in Enum.GetValues(typeof(KingContract)))
                if (KingScoring.IsCeza(c)) CezaPlayed[c] = 0;
            Chooser = firstChooser;
            HandSource = PendingHandSource; PendingHandSource = null;
            StartHand();
        }

        void StartHand()
        {
            HandNumber++;
            Hands = HandSource != null ? HandSource(HandNumber) : Deck.Deal(unchecked(baseSeed * 37 + HandNumber));
            HandScores = new int[4];
            TrickIndex = 0; penaltiesTaken = 0;
            heartsBroken = false; trumpBroken = false;
            Trump = null; LastTrick = null;
            Phase = KingPhase.Choosing;
            CurrentPlayer = Chooser;
        }

        /// <summary>Seçen oyuncunun şu an seçebileceği kontratlar.</summary>
        public List<KingContract> AvailableContracts(int player)
        {
            var list = new List<KingContract>();
            if (player != Chooser || Phase != KingPhase.Choosing) return list;
            if (CezaLeft[player] > 0)
                foreach (var kv in CezaPlayed)
                    if (kv.Value < Rules.MaxPlaysPerCeza) list.Add(kv.Key);
            if (KozLeft[player] > 0) list.Add(KingContract.Koz);
            // Güvenlik: kotalar tükendi ama hiçbir ceza kalmadıysa koz'a izin ver
            if (list.Count == 0) list.Add(KingContract.Koz);
            return list;
        }

        public void ChooseContract(int player, KingContract contract, Suit? trump = null)
        {
            if (Phase != KingPhase.Choosing || player != Chooser) throw new GameException("Seçim sırası sizde değil");
            if (!AvailableContracts(player).Contains(contract)) throw new GameException("Bu oyun seçilemez");
            if (contract == KingContract.Koz && !trump.HasValue) throw new GameException("Koz rengi seçin");

            Contract = contract;
            Trump = contract == KingContract.Koz ? trump : null;
            if (contract == KingContract.Koz) KozLeft[player]--;
            else { CezaLeft[player]--; CezaPlayed[contract]++; }

            Phase = KingPhase.Playing;
            CurrentPlayer = Chooser;
            CurrentTrick = new Trick(Chooser);
        }

        public List<Card> LegalMoves(int player)
        {
            if (Phase != KingPhase.Playing || player != CurrentPlayer) return new List<Card>();
            var hand = Hands[player];

            if (CurrentTrick.IsEmpty)
            {
                IEnumerable<Card> allowed = hand;
                bool heartRestricted = Contract == KingContract.KupaAlmaz || Contract == KingContract.Rifki;
                if (heartRestricted && !heartsBroken) allowed = allowed.Where(c => c.Suit != Suit.Kupa);
                if (Trump.HasValue && !trumpBroken) allowed = allowed.Where(c => c.Suit != Trump.Value);
                var l = allowed.ToList();
                return l.Count > 0 ? l : new List<Card>(hand);
            }

            Suit led = CurrentTrick.LedSuit;
            var winner = CurrentTrick.CurrentWinner(Trump).Card;
            var follow = hand.Where(c => c.Suit == led).ToList();

            if (follow.Count > 0)
            {
                // Rıfkı: kupa açıldı, yerde As varsa Papaz atılmak zorunda
                if (Rules.ForcedDiscard && Contract == KingContract.Rifki && led == Suit.Kupa
                    && follow.Any(KingScoring.IsRifki)
                    && CurrentTrick.Cards.Any(x => x.Card.Suit == Suit.Kupa && x.Card.Rank == Rank.As))
                    return follow.Where(KingScoring.IsRifki).ToList();

                if (Rules.MustOvertake)
                {
                    bool trumpedOver = Trump.HasValue && led != Trump.Value && winner.Suit == Trump.Value;
                    var higher = follow.Where(c => c.Rank > winner.Rank).ToList();
                    if (!trumpedOver && higher.Count > 0) return higher;
                }
                return follow;
            }

            // Renk yok
            if (Trump.HasValue && Rules.MustTrumpWhenVoid)
            {
                var trumps = hand.Where(c => c.Suit == Trump.Value).ToList();
                if (trumps.Count > 0) return trumps;
            }
            if (Rules.ForcedDiscard)
            {
                Func<Card, bool> forced = null;
                if (Contract == KingContract.Rifki) forced = KingScoring.IsRifki;
                else if (Contract == KingContract.KizAlmaz) forced = KingScoring.IsKiz;
                else if (Contract == KingContract.ErkekAlmaz) forced = KingScoring.IsErkek;
                else if (Contract == KingContract.KupaAlmaz) forced = c => c.Suit == Suit.Kupa;
                if (forced != null)
                {
                    var f = hand.Where(forced).ToList();
                    if (f.Count > 0) return f;
                }
            }
            return new List<Card>(hand);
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
            if (Phase != KingPhase.Playing || player != CurrentPlayer) throw new GameException("Sıra sizde değil");
            if (!trusted && !LegalMoves(player).Contains(card)) throw new GameException($"{card} oynanamaz");

            Hands[player].Remove(card);
            CurrentTrick.Cards.Add(new PlayedCard(player, card));
            if (card.Suit == Suit.Kupa) heartsBroken = true;
            if (Trump.HasValue && card.Suit == Trump.Value) trumpBroken = true;

            if (!CurrentTrick.IsComplete()) { CurrentPlayer = Seats.Next(player); return; }

            int winner = CurrentTrick.CurrentWinner(Trump).Player;
            int pts = KingScoring.ScoreTrick(Contract, CurrentTrick, TrickIndex);
            HandScores[winner] += pts;
            penaltiesTaken += CountPenaltyItems(CurrentTrick);
            LastTrick = CurrentTrick;
            TrickIndex++;

            if (Hands[0].Count == 0 || AllPenaltiesTaken()) { FinishHand(); return; }

            CurrentTrick = new Trick(winner);
            CurrentPlayer = winner;
        }

        int CountPenaltyItems(Trick t)
        {
            var cards = t.Cards.Select(x => x.Card);
            switch (Contract)
            {
                case KingContract.KupaAlmaz: return cards.Count(c => c.Suit == Suit.Kupa);
                case KingContract.ErkekAlmaz: return cards.Count(KingScoring.IsErkek);
                case KingContract.KizAlmaz: return cards.Count(KingScoring.IsKiz);
                case KingContract.Rifki: return cards.Count(KingScoring.IsRifki);
            }
            return 0;
        }

        /// <summary>Tüm ceza kartları çıktıysa el erken biter (oyuncuyu bekletmez).</summary>
        bool AllPenaltiesTaken()
        {
            switch (Contract)
            {
                case KingContract.KupaAlmaz: return penaltiesTaken >= 13;
                case KingContract.ErkekAlmaz: return penaltiesTaken >= 8;
                case KingContract.KizAlmaz: return penaltiesTaken >= 4;
                case KingContract.Rifki: return penaltiesTaken >= 1;
            }
            return false;
        }

        void FinishHand()
        {
            var r = new KingHandResult { Chooser = Chooser, Contract = Contract, Trump = Trump, Delta = (int[])HandScores.Clone() };
            for (int p = 0; p < 4; p++) Scores[p] += HandScores[p];
            History.Add(r);
            Phase = HandNumber >= Rules.TotalHands ? KingPhase.MatchOver : KingPhase.HandOver;
        }

        public void NextHand()
        {
            if (Phase != KingPhase.HandOver) throw new GameException("El bitmedi");
            Chooser = Seats.Next(Chooser);
            StartHand();
        }

        public int Leader()
        {
            int best = 0;
            for (int p = 1; p < 4; p++) if (Scores[p] > Scores[best]) best = p;
            return best;
        }
    }
}
