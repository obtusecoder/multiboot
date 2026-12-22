using System.Formats.Asn1;
using System.Security.Cryptography.X509Certificates;

namespace MultiBootUSB.Core;

/// <summary>Whether an ISO can start with Secure Boot on, judged from who signed its boot file or kernel.</summary>
public enum SecureBootStatus { Unknown = 0, Signed = 1, NeedsOff = 2 }

/// <summary>
/// Reads the signatures inside an EFI boot file or Linux kernel (Authenticode, in the PE file's
/// certificate table) and says whether the stick can start it with Secure Boot on:
/// - an ISO's own boot file is started by the PC's firmware rules, so it needs Microsoft's signature;
/// - a kernel started by the stick's own menu (Ubuntu-type and whole-ISO entries) is checked by the
///   stick's shim, which trusts Canonical's key.
/// It can't tell whether a PC has since blocked an old signed file (that's what Check this PC, F9, is for).
/// </summary>
public static class SecureBootCheck
{
    public static SecureBootStatus ForLoader(string path) => Judge(path, "Microsoft");
    public static SecureBootStatus ForKernel(string path) => Judge(path, "Canonical");

    public static SecureBootStatus ForKernel(byte[] kernel) => Judge(kernel, "Canonical");

    static SecureBootStatus Judge(byte[] pe, string trusted) =>
        Issuers(pe) is not { } issuers ? SecureBootStatus.Unknown   // not a PE file
            : issuers.Any(i => i.Contains(trusted, StringComparison.OrdinalIgnoreCase)) ? SecureBootStatus.Signed : SecureBootStatus.NeedsOff;

    static SecureBootStatus Judge(string path, string trusted)
    {
        try
        {
            if (!File.Exists(path)) return SecureBootStatus.Unknown;
            return Judge(File.ReadAllBytes(path), trusted);
        }
        catch { return SecureBootStatus.Unknown; }
    }

    /// <summary>
    /// The issuers of every signature in a PE file (empty list = not signed; null = not a PE file).
    /// </summary>
    public static List<string>? Issuers(byte[] pe)
    {
        if (pe.Length < 0x40 || pe[0] != 'M' || pe[1] != 'Z') return null;
        int peOff = BitConverter.ToInt32(pe, 0x3C);
        if (peOff <= 0 || peOff + 24 > pe.Length || BitConverter.ToUInt32(pe, peOff) != 0x00004550) return null;
        int opt = peOff + 24;
        ushort magic = BitConverter.ToUInt16(pe, opt);
        int dirs = magic switch { 0x10B => opt + 96, 0x20B => opt + 112, _ => -1 };
        if (dirs < 0 || dirs + 5 * 8 > pe.Length) return null;
        int numDirs = BitConverter.ToInt32(pe, dirs - 4);
        var result = new List<string>();
        if (numDirs <= 4) return result;
        int secOff = BitConverter.ToInt32(pe, dirs + 4 * 8);
        int secSize = BitConverter.ToInt32(pe, dirs + 4 * 8 + 4);
        if (secOff <= 0 || secSize <= 8 || (long)secOff + secSize > pe.Length) return result;

        // WIN_CERTIFICATE entries, each 8-byte aligned: length, revision, type (2 = PKCS#7), data
        int pos = secOff, end = secOff + secSize;
        while (pos + 8 <= end)
        {
            int len = BitConverter.ToInt32(pe, pos);
            ushort type = BitConverter.ToUInt16(pe, pos + 6);
            if (len < 8 || pos + len > end) break;
            if (type == 2)
                try { result.AddRange(SignerIssuers(pe.AsMemory(pos + 8, len - 8))); } catch { /* unreadable signature */ }
            pos += (len + 7) & ~7;
        }
        return result;
    }

    /// <summary>Issuer names of the signers in a PKCS#7 SignedData blob.</summary>
    static IEnumerable<string> SignerIssuers(ReadOnlyMemory<byte> der)
    {
        var names = new List<string>();
        var content = new AsnReader(der, AsnEncodingRules.BER).ReadSequence();
        content.ReadObjectIdentifier();                                          // signedData
        var signed = content.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0)).ReadSequence();
        signed.ReadInteger();                                                    // version
        signed.ReadSetOf();                                                      // digest algorithms
        signed.ReadSequence();                                                   // signed content
        while (signed.HasData)
        {
            var tag = signed.PeekTag();
            if (tag.TagClass == TagClass.ContextSpecific) { signed.ReadEncodedValue(); continue; }   // certificates, CRLs
            var infos = signed.ReadSetOf();
            while (infos.HasData)
            {
                var info = infos.ReadSequence();
                info.ReadInteger();                                              // version
                if (info.PeekTag().TagClass != TagClass.Universal) continue;     // signer named by key id only
                var sid = info.ReadSequence();                                   // issuer and serial number
                var issuer = sid.ReadEncodedValue();
                names.Add(new X500DistinguishedName(issuer.ToArray()).Name);
            }
        }
        return names;
    }
}
