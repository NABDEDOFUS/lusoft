using System.Security.Cryptography;
using System.Text;

namespace DofusTurnFocus;

/// Sécurité des échanges hub ↔ agent après appairage :
///   - chaque message porte une signature (HMAC-SHA256) et son heure d'envoi : un appareil du réseau
///     ne peut ni en fabriquer ni en rejouer un vieux ;
///   - le texte sensible (presse-papiers, interfaces Dofus) est chiffré (AES-GCM).
/// L'appairage : le hub affiche un code à usage unique, tapé une fois dans l'agent. Les deux PC échangent
/// des clés publiques (ECDH P-256) prouvées avec ce code : la clé commune ne passe jamais sur le réseau.
public static class Secure
{
    /// Écart d'horloge toléré entre les deux PC.
    public const long MaxSkewMs = 5 * 60_000;
    public const int CodeDigits = 6;

    static readonly UTF8Encoding Utf8 = new(false);

    static byte[] Sub(byte[] key, string label) => HMACSHA256.HashData(key, Utf8.GetBytes("LuSoft:" + label));

    static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// Contenu signé : chaque champ précédé de sa longueur (aucune ambiguïté de découpage).
    static byte[] Canon(Msg m)
    {
        var sb = new StringBuilder();
        void F(string? s) { s ??= ""; sb.Append(s.Length).Append(':').Append(s).Append('|'); }
        F(m.T); F(m.Pc); F(m.Char); F(m.Text); F(m.Port.ToString()); F(m.Ver); F(m.Upd); F(m.Id); F(m.Ts.ToString());
        F(m.Chars == null ? "-" : string.Concat(m.Chars.Select(c => $"{c.Name?.Length}:{c.Name}{c.Class?.Length}:{c.Class};")));
        return Utf8.GetBytes(sb.ToString());
    }

    public static void Sign(Msg m, byte[] key)
    {
        m.Ts = Now;
        m.Mac = Convert.ToBase64String(HMACSHA256.HashData(Sub(key, "mac"), Canon(m)));
    }

    /// null si le message est bien signé et récent, sinon la raison du refus.
    public static string? Check(Msg m, byte[] key)
    {
        if (string.IsNullOrEmpty(m.Mac)) return "non signé";
        byte[] got;
        try { got = Convert.FromBase64String(m.Mac); } catch { return "signature illisible"; }
        var want = HMACSHA256.HashData(Sub(key, "mac"), Canon(m));
        if (!CryptographicOperations.FixedTimeEquals(got, want)) return "signature fausse";
        if (Math.Abs(Now - m.Ts) > MaxSkewMs) return "heure trop éloignée (horloges des deux PC décalées ?)";
        return null;
    }

    /// Chiffre un texte : base64(nonce 12 o | chiffré | étiquette 16 o).
    public static string Seal(byte[] key, string text)
    {
        var plain = Utf8.GetBytes(text);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(Sub(key, "enc"), 16)) aes.Encrypt(nonce, plain, cipher, tag);
        return Convert.ToBase64String([.. nonce, .. cipher, .. tag]);
    }

    /// Déchiffre ; null si le texte a été modifié ou ne vient pas de la bonne clé.
    public static string? Open(byte[] key, string sealedText)
    {
        try
        {
            var all = Convert.FromBase64String(sealedText);
            if (all.Length < 28) return null;
            var nonce = all[..12];
            var tag = all[^16..];
            var cipher = all[12..^16];
            var plain = new byte[cipher.Length];
            using (var aes = new AesGcm(Sub(key, "enc"), 16)) aes.Decrypt(nonce, cipher, tag, plain);
            return Utf8.GetString(plain);
        }
        catch { return null; }
    }

    // ---------- Appairage ----------

    /// Code à usage unique affiché par le hub (6 chiffres).
    public static string NewCode() => RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");

    /// Code tapé par l'utilisateur, débarrassé des espaces ; null s'il n'a pas la bonne forme.
    public static string? CleanCode(string? s)
    {
        var d = new string((s ?? "").Where(char.IsDigit).ToArray());
        return d.Length == CodeDigits ? d : null;
    }

    /// Appairage en un clic : 4 chiffres tirés de la clé publique de l'agent, affichés sur les deux PC
    /// pour vérifier à l'œil que le hub accepte bien ce PC-là (et pas un appareil qui en prend le nom).
    public static string Fingerprint(string publicKey) =>
        (BitConverter.ToUInt32(SHA256.HashData(Utf8.GetBytes("LuSoft-fp:" + publicKey)), 0) % 10_000).ToString("D4");

    public static ECDiffieHellman NewKeyPair() => ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

    public static string PublicKey(ECDiffieHellman k) => Convert.ToBase64String(k.ExportSubjectPublicKeyInfo());

    /// Preuve que l'expéditeur connaît le code, liée aux clés publiques échangées.
    public static string Proof(string code, params string[] parts) =>
        Convert.ToBase64String(HMACSHA256.HashData(Utf8.GetBytes("LuSoft-pair:" + code), Utf8.GetBytes(string.Join("|", parts.Select(p => $"{p.Length}:{p}")))));

    public static bool ProofOk(string? got, string code, params string[] parts)
    {
        if (string.IsNullOrEmpty(got)) return false;
        try { return CryptographicOperations.FixedTimeEquals(Convert.FromBase64String(got), Convert.FromBase64String(Proof(code, parts))); }
        catch { return false; }
    }

    /// Clé commune (32 octets) à partir de ma paire de clés et de la clé publique de l'autre PC.
    public static byte[]? SharedKey(ECDiffieHellman mine, string otherPublic, string code)
    {
        try
        {
            using var other = ECDiffieHellman.Create();
            other.ImportSubjectPublicKeyInfo(Convert.FromBase64String(otherPublic), out _);
            return mine.DeriveKeyFromHash(other.PublicKey, HashAlgorithmName.SHA256, Utf8.GetBytes("LuSoft-pair:" + code), null);
        }
        catch { return null; }
    }
}
