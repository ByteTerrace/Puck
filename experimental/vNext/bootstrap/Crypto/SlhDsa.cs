using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Puck.Crypto;

/// <summary>
/// SLH-DSA-SHA2-128s (FIPS 205, security category 1): the owner's root key (spec/release.md §2), which signs certificates
/// rarely. Written in C# from FIPS 205, each method naming its algorithm, because .NET's SlhDsa has no Windows provider
/// (and is [Experimental] in .NET 11); it is the reference the stub's verifier in the language is checked against. The
/// SHA2-128 sets hash with SHA-256 alone (§11.2.1): F, H, T_l and PRF over the compressed address, PRF_msg as
/// HMAC-SHA-256 and H_msg as MGF1-SHA-256, all on the platform's SHA-256 (FIPS 180-4). Not constant-time: the root
/// signs on its owner's machine, and verification handles only public data.
/// </summary>
public static class SlhDsaSha2128s {
    // FIPS 205 Table 2, SLH-DSA-SHA2-128s.
    const int N = 16, H = 63, D = 7, HPrime = 9, A = 12, K = 14, LgW = 4;
    const int W = 1 << LgW;
    const int Len1 = 8 * N / LgW;              // (5.1)
    const int Len2 = 3;                        // (5.3): floor(log2(len1 (w - 1)) / lg_w) + 1
    const int Len = Len1 + Len2;
    const int XmssSize = (Len + HPrime) * N;
    const int ForsSize = K * (A + 1) * N;
    public const int PublicKeySize = 2 * N;
    public const int SecretKeySize = 4 * N;
    public const int SignatureSize = (1 + K * (1 + A) + H + D * Len) * N;
    public const int SeedSize = N;

    // Address types (§4.2).
    const uint WotsHash = 0, WotsPk = 1, Tree = 2, ForsTree = 3, ForsRoots = 4, WotsPrf = 5, ForsPrf = 6;

    /// <summary>A key pair from fresh randomness (Algorithm 21).</summary>
    public static (byte[] Secret, byte[] Public) GenerateKey() =>
        KeyGen(RandomNumberGenerator.GetBytes(N), RandomNumberGenerator.GetBytes(N), RandomNumberGenerator.GetBytes(N));

    /// <summary>slh_keygen_internal (Algorithm 18): SK = SK.seed ‖ SK.prf ‖ PK.seed ‖ PK.root, PK = PK.seed ‖ PK.root.</summary>
    public static (byte[] Secret, byte[] Public) KeyGen(ReadOnlySpan<byte> skSeed, ReadOnlySpan<byte> skPrf, ReadOnlySpan<byte> pkSeed) {
        if (skSeed.Length != N || skPrf.Length != N || pkSeed.Length != N) {
            throw new ArgumentException($"SLH-DSA-SHA2-128s seeds are {N} bytes each");
        }
        var c = new Hashes(pkSeed.ToArray(), skSeed.ToArray());
        var adrs = new Adrs();
        adrs.SetLayer(D - 1);
        var root = new byte[N];
        XmssNode(c, 0, HPrime, adrs, root);
        return ([.. skSeed, .. skPrf, .. pkSeed, .. root], [.. pkSeed, .. root]);
    }

    /// <summary>slh_sign (Algorithm 22), pure: M' = 0 ‖ |ctx| ‖ ctx ‖ M. An empty <paramref name="addrnd"/> is the
    /// deterministic variant (opt_rand = PK.seed); otherwise it is the n bytes of fresh randomness that hedge it.</summary>
    public static byte[] Sign(ReadOnlySpan<byte> secret, ReadOnlySpan<byte> message, ReadOnlySpan<byte> context, ReadOnlySpan<byte> addrnd) {
        if (context.Length > 255) {
            throw new ArgumentException("an SLH-DSA context is at most 255 bytes");
        }
        return SignInternal(secret, [0, (byte)context.Length, .. context, .. message], addrnd);
    }

    /// <summary>slh_verify (Algorithm 24), pure.</summary>
    public static bool Verify(ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> message, ReadOnlySpan<byte> context, ReadOnlySpan<byte> signature) =>
        context.Length <= 255 && VerifyInternal(publicKey, [0, (byte)context.Length, .. context, .. message], signature);

    /// <summary>slh_sign_internal (Algorithm 19).</summary>
    public static byte[] SignInternal(ReadOnlySpan<byte> secret, ReadOnlySpan<byte> message, ReadOnlySpan<byte> addrnd) {
        if (secret.Length != SecretKeySize || addrnd.Length is not (0 or N)) {
            throw new ArgumentException($"an SLH-DSA-SHA2-128s secret key is {SecretKeySize} bytes and addrnd {N} bytes (or none, for the deterministic variant)");
        }
        var skSeed = secret[..N];
        var skPrf = secret[N..(2 * N)];
        var pkSeed = secret[(2 * N)..(3 * N)];
        var pkRoot = secret[(3 * N)..];
        var c = new Hashes(pkSeed.ToArray(), skSeed.ToArray());
        var signature = new byte[SignatureSize];
        using (var prf = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, skPrf)) {  // PRF_msg(SK.prf, opt_rand, M)
            prf.AppendData(addrnd.Length == 0 ? pkSeed : addrnd);
            prf.AppendData(message);
            prf.GetHashAndReset().AsSpan(0, N).CopyTo(signature);
        }
        var (md, idxTree, idxLeaf) = Digest(signature.AsSpan(0, N), pkSeed, pkRoot, message);
        var adrs = new Adrs();
        adrs.SetTree(idxTree);
        adrs.SetTypeAndClear(ForsTree);
        adrs.SetKeyPair(idxLeaf);
        var fors = signature.AsSpan(N, ForsSize);
        ForsSign(c, md, adrs, fors);
        Span<byte> pkFors = stackalloc byte[N];
        ForsPkFromSig(c, fors, md, adrs, pkFors);
        HtSign(c, pkFors, idxTree, idxLeaf, signature.AsSpan(N + ForsSize));
        return signature;
    }

    /// <summary>slh_verify_internal (Algorithm 20).</summary>
    public static bool VerifyInternal(ReadOnlySpan<byte> publicKey, ReadOnlySpan<byte> message, ReadOnlySpan<byte> signature) {
        if (publicKey.Length != PublicKeySize || signature.Length != SignatureSize) {
            return false;
        }
        var pkSeed = publicKey[..N];
        var pkRoot = publicKey[N..];
        var c = new Hashes(pkSeed.ToArray(), []);
        var (md, idxTree, idxLeaf) = Digest(signature[..N], pkSeed, pkRoot, message);
        var adrs = new Adrs();
        adrs.SetTree(idxTree);
        adrs.SetTypeAndClear(ForsTree);
        adrs.SetKeyPair(idxLeaf);
        Span<byte> pkFors = stackalloc byte[N];
        ForsPkFromSig(c, signature.Slice(N, ForsSize), md, adrs, pkFors);
        return HtVerify(c, pkFors, signature[(N + ForsSize)..], idxTree, idxLeaf, pkRoot);
    }

    /// <summary>H_msg (§11.2.1) and Algorithm 19's lines 7-10: the FORS message, the tree and the leaf.</summary>
    static (byte[] Md, ulong Tree, uint Leaf) Digest(ReadOnlySpan<byte> r, ReadOnlySpan<byte> pkSeed, ReadOnlySpan<byte> pkRoot, ReadOnlySpan<byte> message) {
        Span<byte> seed = stackalloc byte[2 * N + 32 + 4];
        using (var inner = IncrementalHash.CreateHash(HashAlgorithmName.SHA256)) {
            inner.AppendData(r);
            inner.AppendData(pkSeed);
            inner.AppendData(pkRoot);
            inner.AppendData(message);
            inner.GetHashAndReset(seed.Slice(2 * N, 32));
        }
        r.CopyTo(seed);
        pkSeed.CopyTo(seed[N..]);
        Span<byte> digest = stackalloc byte[32];  // MGF1-SHA-256(R ‖ PK.seed ‖ SHA-256(...), m = 30): one block, counter 0
        SHA256.HashData(seed, digest);
        var md = digest[..21].ToArray();                                        // ceil(k a / 8)
        var tree = BinaryPrimitives.ReadUInt64BigEndian([0, .. digest.Slice(21, 7)]) & ((1UL << (H - H / D)) - 1);
        var leaf = (uint)BinaryPrimitives.ReadUInt16BigEndian(digest.Slice(28, 2)) & ((1u << (H / D)) - 1);
        return (md, tree, leaf);
    }

    /// <summary>base_2b (Algorithm 4).</summary>
    static void Base2b(ReadOnlySpan<byte> x, int b, Span<int> result) {
        int at = 0, bits = 0;
        long total = 0;
        for (var o = 0; o < result.Length; o++) {
            while (bits < b) {
                total = (total << 8) | x[at++];
                bits += 8;
            }
            bits -= b;
            result[o] = (int)((total >> bits) & ((1 << b) - 1));
            total &= (1L << bits) - 1;
        }
    }

    /// <summary>chain (Algorithm 5), in place.</summary>
    static void Chain(Hashes c, Span<byte> x, int i, int s, Adrs adrs) {
        for (var j = i; j < i + s; j++) {
            adrs.SetHash((uint)j);
            c.Tweak(adrs, x, x);
        }
    }

    /// <summary>Algorithm 7's lines 1-9: the message's base-w digits and its checksum's.</summary>
    static void WotsDigits(ReadOnlySpan<byte> m, Span<int> digits) {
        Base2b(m, LgW, digits[..Len1]);
        var checksum = 0;
        for (var i = 0; i < Len1; i++) {
            checksum += W - 1 - digits[i];
        }
        checksum <<= (8 - Len2 * LgW % 8) % 8;
        Base2b([(byte)(checksum >> 8), (byte)checksum], LgW, digits[Len1..]);
    }

    /// <summary>wots_pkGen (Algorithm 6).</summary>
    static void WotsPkGen(Hashes c, Adrs adrs, Span<byte> pk) {
        var sk = adrs.Copy();
        sk.SetTypeAndClear(WotsPrf);
        sk.SetKeyPair(adrs.KeyPair);
        Span<byte> tmp = stackalloc byte[Len * N];
        for (var i = 0; i < Len; i++) {
            sk.SetChain((uint)i);
            var t = tmp.Slice(i * N, N);
            c.Prf(sk, t);
            adrs.SetChain((uint)i);
            Chain(c, t, 0, W - 1, adrs);
        }
        var pkAdrs = adrs.Copy();
        pkAdrs.SetTypeAndClear(WotsPk);
        pkAdrs.SetKeyPair(adrs.KeyPair);
        c.Tweak(pkAdrs, tmp, pk);
    }

    /// <summary>wots_sign (Algorithm 7).</summary>
    static void WotsSign(Hashes c, ReadOnlySpan<byte> m, Adrs adrs, Span<byte> sig) {
        Span<int> digits = stackalloc int[Len];
        WotsDigits(m, digits);
        var sk = adrs.Copy();
        sk.SetTypeAndClear(WotsPrf);
        sk.SetKeyPair(adrs.KeyPair);
        for (var i = 0; i < Len; i++) {
            sk.SetChain((uint)i);
            var s = sig.Slice(i * N, N);
            c.Prf(sk, s);
            adrs.SetChain((uint)i);
            Chain(c, s, 0, digits[i], adrs);
        }
    }

    /// <summary>wots_pkFromSig (Algorithm 8).</summary>
    static void WotsPkFromSig(Hashes c, ReadOnlySpan<byte> sig, ReadOnlySpan<byte> m, Adrs adrs, Span<byte> pk) {
        Span<int> digits = stackalloc int[Len];
        WotsDigits(m, digits);
        Span<byte> tmp = stackalloc byte[Len * N];
        sig[..(Len * N)].CopyTo(tmp);
        for (var i = 0; i < Len; i++) {
            adrs.SetChain((uint)i);
            Chain(c, tmp.Slice(i * N, N), digits[i], W - 1 - digits[i], adrs);
        }
        var pkAdrs = adrs.Copy();
        pkAdrs.SetTypeAndClear(WotsPk);
        pkAdrs.SetKeyPair(adrs.KeyPair);
        c.Tweak(pkAdrs, tmp, pk);
    }

    /// <summary>xmss_node (Algorithm 9).</summary>
    static void XmssNode(Hashes c, uint i, int z, Adrs adrs, Span<byte> node) {
        if (z == 0) {
            adrs.SetTypeAndClear(WotsHash);
            adrs.SetKeyPair(i);
            WotsPkGen(c, adrs, node);
            return;
        }
        Span<byte> pair = stackalloc byte[2 * N];
        XmssNode(c, 2 * i, z - 1, adrs, pair[..N]);
        XmssNode(c, 2 * i + 1, z - 1, adrs, pair[N..]);
        adrs.SetTypeAndClear(Tree);
        adrs.SetTreeHeight((uint)z);
        adrs.SetTreeIndex(i);
        c.Tweak(adrs, pair, node);
    }

    /// <summary>xmss_sign (Algorithm 10): the WOTS+ signature, then the authentication path.</summary>
    static void XmssSign(Hashes c, ReadOnlySpan<byte> m, uint idx, Adrs adrs, Span<byte> sig) {
        for (var j = 0; j < HPrime; j++) {
            XmssNode(c, (idx >> j) ^ 1, j, adrs, sig.Slice((Len + j) * N, N));
        }
        adrs.SetTypeAndClear(WotsHash);
        adrs.SetKeyPair(idx);
        WotsSign(c, m, adrs, sig[..(Len * N)]);
    }

    /// <summary>xmss_pkFromSig (Algorithm 11). <paramref name="m"/> and <paramref name="root"/> may be the same span.</summary>
    static void XmssPkFromSig(Hashes c, uint idx, ReadOnlySpan<byte> sig, ReadOnlySpan<byte> m, Adrs adrs, Span<byte> root) {
        adrs.SetTypeAndClear(WotsHash);
        adrs.SetKeyPair(idx);
        Span<byte> node = stackalloc byte[N];
        WotsPkFromSig(c, sig, m, adrs, node);
        adrs.SetTypeAndClear(Tree);
        adrs.SetTreeIndex(idx);
        Span<byte> pair = stackalloc byte[2 * N];
        for (var k = 0; k < HPrime; k++) {
            adrs.SetTreeHeight((uint)(k + 1));
            var auth = sig.Slice((Len + k) * N, N);
            if (((idx >> k) & 1) == 0) {
                adrs.SetTreeIndex(adrs.TreeIndex / 2);
                node.CopyTo(pair);
                auth.CopyTo(pair[N..]);
            } else {
                adrs.SetTreeIndex((adrs.TreeIndex - 1) / 2);
                auth.CopyTo(pair);
                node.CopyTo(pair[N..]);
            }
            c.Tweak(adrs, pair, node);
        }
        node.CopyTo(root);
    }

    /// <summary>ht_sign (Algorithm 12).</summary>
    static void HtSign(Hashes c, ReadOnlySpan<byte> m, ulong idxTree, uint idxLeaf, Span<byte> sig) {
        var adrs = new Adrs();
        adrs.SetTree(idxTree);
        XmssSign(c, m, idxLeaf, adrs, sig[..XmssSize]);
        Span<byte> root = stackalloc byte[N];
        XmssPkFromSig(c, idxLeaf, sig[..XmssSize], m, adrs, root);
        for (var j = 1; j < D; j++) {
            idxLeaf = (uint)(idxTree & ((1u << HPrime) - 1));
            idxTree >>= HPrime;
            adrs.SetLayer((uint)j);
            adrs.SetTree(idxTree);
            var layer = sig.Slice(j * XmssSize, XmssSize);
            XmssSign(c, root, idxLeaf, adrs, layer);
            if (j < D - 1) {
                XmssPkFromSig(c, idxLeaf, layer, root, adrs, root);
            }
        }
    }

    /// <summary>ht_verify (Algorithm 13).</summary>
    static bool HtVerify(Hashes c, ReadOnlySpan<byte> m, ReadOnlySpan<byte> sig, ulong idxTree, uint idxLeaf, ReadOnlySpan<byte> pkRoot) {
        var adrs = new Adrs();
        adrs.SetTree(idxTree);
        Span<byte> node = stackalloc byte[N];
        XmssPkFromSig(c, idxLeaf, sig[..XmssSize], m, adrs, node);
        for (var j = 1; j < D; j++) {
            idxLeaf = (uint)(idxTree & ((1u << HPrime) - 1));
            idxTree >>= HPrime;
            adrs.SetLayer((uint)j);
            adrs.SetTree(idxTree);
            XmssPkFromSig(c, idxLeaf, sig.Slice(j * XmssSize, XmssSize), node, adrs, node);
        }
        return node.SequenceEqual(pkRoot);
    }

    /// <summary>fors_skGen (Algorithm 14).</summary>
    static void ForsSkGen(Hashes c, Adrs adrs, uint idx, Span<byte> sk) {
        var skAdrs = adrs.Copy();
        skAdrs.SetTypeAndClear(ForsPrf);
        skAdrs.SetKeyPair(adrs.KeyPair);
        skAdrs.SetTreeIndex(idx);
        c.Prf(skAdrs, sk);
    }

    /// <summary>fors_node (Algorithm 15).</summary>
    static void ForsNode(Hashes c, uint i, int z, Adrs adrs, Span<byte> node) {
        if (z == 0) {
            Span<byte> sk = stackalloc byte[N];
            ForsSkGen(c, adrs, i, sk);
            adrs.SetTreeHeight(0);
            adrs.SetTreeIndex(i);
            c.Tweak(adrs, sk, node);
            return;
        }
        Span<byte> pair = stackalloc byte[2 * N];
        ForsNode(c, 2 * i, z - 1, adrs, pair[..N]);
        ForsNode(c, 2 * i + 1, z - 1, adrs, pair[N..]);
        adrs.SetTreeHeight((uint)z);
        adrs.SetTreeIndex(i);
        c.Tweak(adrs, pair, node);
    }

    /// <summary>fors_sign (Algorithm 16): per tree, the secret value then its authentication path.</summary>
    static void ForsSign(Hashes c, ReadOnlySpan<byte> md, Adrs adrs, Span<byte> sig) {
        Span<int> indices = stackalloc int[K];
        Base2b(md, A, indices);
        for (var i = 0; i < K; i++) {
            var part = sig.Slice(i * (A + 1) * N, (A + 1) * N);
            ForsSkGen(c, adrs, (uint)((i << A) + indices[i]), part[..N]);
            for (var j = 0; j < A; j++) {
                ForsNode(c, (uint)((i << (A - j)) + ((indices[i] >> j) ^ 1)), j, adrs, part.Slice((1 + j) * N, N));
            }
        }
    }

    /// <summary>fors_pkFromSig (Algorithm 17).</summary>
    static void ForsPkFromSig(Hashes c, ReadOnlySpan<byte> sig, ReadOnlySpan<byte> md, Adrs adrs, Span<byte> pk) {
        Span<int> indices = stackalloc int[K];
        Base2b(md, A, indices);
        Span<byte> roots = stackalloc byte[K * N];
        Span<byte> node = stackalloc byte[N];
        Span<byte> pair = stackalloc byte[2 * N];
        for (var i = 0; i < K; i++) {
            var part = sig.Slice(i * (A + 1) * N, (A + 1) * N);
            adrs.SetTreeHeight(0);
            adrs.SetTreeIndex((uint)((i << A) + indices[i]));
            c.Tweak(adrs, part[..N], node);
            for (var j = 0; j < A; j++) {
                adrs.SetTreeHeight((uint)(j + 1));
                var auth = part.Slice((1 + j) * N, N);
                if (((indices[i] >> j) & 1) == 0) {
                    adrs.SetTreeIndex(adrs.TreeIndex / 2);
                    node.CopyTo(pair);
                    auth.CopyTo(pair[N..]);
                } else {
                    adrs.SetTreeIndex((adrs.TreeIndex - 1) / 2);
                    auth.CopyTo(pair);
                    node.CopyTo(pair[N..]);
                }
                c.Tweak(adrs, pair, node);
            }
            node.CopyTo(roots.Slice(i * N, N));
        }
        var pkAdrs = adrs.Copy();
        pkAdrs.SetTypeAndClear(ForsRoots);
        pkAdrs.SetKeyPair(adrs.KeyPair);
        c.Tweak(pkAdrs, roots, pk);
    }

    /// <summary>F, H, T_l and PRF of the SHA2 sets at category 1 (§11.2.1): Trunc_n(SHA-256(PK.seed ‖ toByte(0, 64 - n) ‖
    /// ADRSc ‖ M)), where PRF's M is SK.seed.</summary>
    sealed class Hashes(byte[] pkSeed, byte[] skSeed) {
        public void Tweak(Adrs adrs, ReadOnlySpan<byte> m, Span<byte> output) {
            Span<byte> input = stackalloc byte[64 + 22 + m.Length];
            pkSeed.CopyTo(input);
            input[N..64].Clear();
            adrs.Compress(input.Slice(64, 22));
            m.CopyTo(input[86..]);
            Span<byte> h = stackalloc byte[32];
            SHA256.HashData(input, h);
            h[..N].CopyTo(output);
        }

        public void Prf(Adrs adrs, Span<byte> output) => Tweak(adrs, skSeed, output);
    }

    /// <summary>The 32-byte address (§4.2) and its 22-byte compression for the SHA2 sets (§11.2).</summary>
    sealed class Adrs {
        readonly byte[] b = new byte[32];

        public Adrs Copy() {
            var a = new Adrs();
            b.CopyTo(a.b, 0);
            return a;
        }

        public void SetLayer(uint layer) => BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(0), layer);

        public void SetTree(ulong tree) {
            b.AsSpan(4, 4).Clear();
            BinaryPrimitives.WriteUInt64BigEndian(b.AsSpan(8), tree);
        }

        public void SetTypeAndClear(uint type) {
            BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(16), type);
            b.AsSpan(20, 12).Clear();
        }

        public uint KeyPair => BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(20));
        public void SetKeyPair(uint i) => BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(20), i);
        public void SetChain(uint i) => BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(24), i);
        public void SetTreeHeight(uint z) => BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(24), z);
        public void SetHash(uint i) => BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(28), i);
        public uint TreeIndex => BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(28));
        public void SetTreeIndex(uint i) => BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(28), i);

        /// <summary>ADRSc = ADRS[3] ‖ ADRS[8:16] ‖ ADRS[19] ‖ ADRS[20:32].</summary>
        public void Compress(Span<byte> c) {
            c[0] = b[3];
            b.AsSpan(8, 8).CopyTo(c[1..]);
            c[9] = b[19];
            b.AsSpan(20, 12).CopyTo(c[10..]);
        }
    }
}
