using System.Text.Json;

namespace KahveCards.Server
{
    /// <summary>
    /// Tek tip mesaj (Unity JsonUtility ile uyumlu: düz alanlar, boş değer yerine -1).
    /// İstemci → sunucu: hello{name}, queue{mode}, act{k,v,s}, ready, leave, cancel
    /// Sunucu → istemci: welcome, queued{mode,humans}, start{mode,seat,names,bots,dealer}, deal{hand,cards},
    ///                   act{seat,k,v,s}, end, error{msg}
    /// k: "bid" (v=ihale, -1 pas) | "trump" (v=renk) | "contract" (v=kontrat, s=koz rengi veya -1) | "play" (v=kart id)
    /// Koltuklar sunucu numarasıyla gelir; istemci kendini 0'a döndürür.
    /// </summary>
    public class Msg
    {
        public string t = "";
        public string name = "";
        public string mode = "";
        public string k = "";
        public string msg = "";
        public int seat = -1, hand = -1, dealer = -1, v = -1, s = -1, humans = 0;
        public int[] cards = new int[0];
        public string[] names = new string[0];
        public bool[] bots = new bool[0];

        static readonly JsonSerializerOptions Opts = new JsonSerializerOptions { IncludeFields = true };
        public string ToJson() => JsonSerializer.Serialize(this, Opts);
        public static Msg Parse(string json)
        {
            try { return JsonSerializer.Deserialize<Msg>(json, Opts); }
            catch { return null; }
        }
    }

    public static class Modes
    {
        public static readonly string[] All = { "Ihaleli", "Esli", "KozMaca", "King", "HizliKing" };
        public static bool Valid(string m) => Array.IndexOf(All, m) >= 0;
    }
}
