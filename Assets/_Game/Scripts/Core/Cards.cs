// Kahve Cards - Oyun Motoru (Unity'den bağımsız, saf C#)
// Hem internetsiz mod (Unity içinde) hem online sunucu aynı kodu kullanır.
using System;
using System.Collections.Generic;
using System.Linq;

namespace KahveCards.Core
{
    public enum Suit { Sinek = 0, Karo = 1, Kupa = 2, Maca = 3 }

    /// <summary>2..14 (11=Vale, 12=Kız, 13=Papaz, 14=As)</summary>
    public enum Rank { Iki = 2, Uc, Dort, Bes, Alti, Yedi, Sekiz, Dokuz, On, Vale, Kiz, Papaz, As }

    [Serializable]
    public struct Card : IEquatable<Card>, IComparable<Card>
    {
        public readonly Suit Suit;
        public readonly Rank Rank;

        public Card(Suit suit, Rank rank) { Suit = suit; Rank = rank; }

        /// <summary>0..51 arası benzersiz kimlik (ağ üzerinden göndermek için).</summary>
        public int Id => (int)Suit * 13 + ((int)Rank - 2);
        public static Card FromId(int id) => new Card((Suit)(id / 13), (Rank)(id % 13 + 2));

        public bool Equals(Card other) => Suit == other.Suit && Rank == other.Rank;
        public override bool Equals(object obj) => obj is Card c && Equals(c);
        public override int GetHashCode() => Id;
        public static bool operator ==(Card a, Card b) => a.Equals(b);
        public static bool operator !=(Card a, Card b) => !a.Equals(b);

        /// <summary>Önce renk, sonra değer (eli ekranda sıralamak için).</summary>
        public int CompareTo(Card other) => Id.CompareTo(other.Id);

        static readonly string[] SuitSym = { "♣", "♦", "♥", "♠" };
        static readonly string[] RankSym = { "2", "3", "4", "5", "6", "7", "8", "9", "10", "V", "K", "P", "A" };
        public override string ToString() => RankSym[(int)Rank - 2] + SuitSym[(int)Suit];
    }

    /// <summary>Seed'li deste. Aynı seed = aynı dağıtım (Günün Eli ve online tekrar için).</summary>
    public static class Deck
    {
        public static List<Card> NewDeck()
        {
            var list = new List<Card>(52);
            for (int s = 0; s < 4; s++)
                for (int r = 2; r <= 14; r++)
                    list.Add(new Card((Suit)s, (Rank)r));
            return list;
        }

        public static List<Card>[] Deal(int seed, int players = 4)
        {
            var deck = NewDeck();
            var rng = new Random(seed);
            for (int i = deck.Count - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                var t = deck[i]; deck[i] = deck[j]; deck[j] = t;
            }
            var hands = new List<Card>[players];
            int per = deck.Count / players;
            for (int p = 0; p < players; p++)
            {
                hands[p] = deck.GetRange(p * per, per);
                hands[p].Sort();
            }
            return hands;
        }
    }

    [Serializable]
    public struct PlayedCard
    {
        public int Player;
        public Card Card;
        public PlayedCard(int player, Card card) { Player = player; Card = card; }
    }

    /// <summary>Yerdeki tek el (4 kart).</summary>
    [Serializable]
    public class Trick
    {
        public int Leader;
        public readonly List<PlayedCard> Cards = new List<PlayedCard>(4);

        public Trick(int leader) { Leader = leader; }

        public bool IsEmpty => Cards.Count == 0;
        public bool IsComplete(int players = 4) => Cards.Count == players;
        public Suit LedSuit => Cards[0].Card.Suit;
        public bool ContainsSuit(Suit s) => Cards.Any(c => c.Card.Suit == s);

        /// <summary>Şu an eli alan kart.</summary>
        public PlayedCard CurrentWinner(Suit? trump)
        {
            var best = Cards[0];
            for (int i = 1; i < Cards.Count; i++)
            {
                var c = Cards[i];
                if (Beats(c.Card, best.Card, LedSuit, trump)) best = c;
            }
            return best;
        }

        public static bool Beats(Card a, Card b, Suit led, Suit? trump)
        {
            if (trump.HasValue)
            {
                bool aT = a.Suit == trump.Value, bT = b.Suit == trump.Value;
                if (aT && !bT) return true;
                if (!aT && bT) return false;
                if (aT && bT) return a.Rank > b.Rank;
            }
            if (a.Suit == b.Suit) return a.Rank > b.Rank;
            return a.Suit == led; // b led değilse ve a led ise a kazanır
        }
    }

    /// <summary>Takım tanımı: eşli oyunlarda 0-2 ve 1-3 ortak (karşılıklı oturur).</summary>
    public static class Seats
    {
        public const int Count = 4;
        public static int Next(int p) => (p + 1) % Count;
        public static int Partner(int p) => (p + 2) % Count;
        public static int Team(int p) => p % 2;
    }

    /// <summary>
    /// Online istemci yardımcıları: istemci rakiplerin elini bilmez. Rakip ellerini "yer tutucu" kartlarla doldurur
    /// (sadece sayıları doğru); rakip bir kart oynayınca o kart kimdeyse alınır, oynayanın elinden bir yer tutucu
    /// karşılığında oraya verilir. Böylece el sayıları ve oynanan kartlar her zaman doğrudur, kimse başkasının elini görmez.
    /// </summary>
    public static class HiddenHands
    {
        /// <summary>Kendi elim (seat 0'a göre değil, verilen koltukta) + diğerleri için kalan 39 kartı dağıtır.</summary>
        public static List<Card>[] Build(int mySeat, List<Card> mine, int players = 4)
        {
            var hands = new List<Card>[players];
            var rest = Deck.NewDeck().Where(c => !mine.Contains(c)).ToList();
            int k = 0;
            for (int p = 0; p < players; p++)
            {
                if (p == mySeat) { hands[p] = new List<Card>(mine); hands[p].Sort(); continue; }
                hands[p] = rest.GetRange(k, mine.Count);
                k += mine.Count;
            }
            return hands;
        }

        /// <summary>Oyuncunun elinde bu kart yoksa (gizli el), kartı sahibinden alıp takas eder.</summary>
        public static void EnsureInHand(List<Card>[] hands, int player, Card card)
        {
            if (hands[player].Contains(card)) return;
            for (int o = 0; o < hands.Length; o++)
            {
                if (o == player || !hands[o].Contains(card)) continue;
                hands[o].Remove(card);
                var swap = hands[player][hands[player].Count - 1];
                hands[player].RemoveAt(hands[player].Count - 1);
                hands[o].Add(swap);
                hands[player].Add(card);
                return;
            }
            throw new GameException($"{card} hiçbir elde yok");
        }
    }

    public class GameException : Exception
    {
        public GameException(string msg) : base(msg) { }
    }
}
