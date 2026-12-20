using System;
using System.IO;
using System.Linq;
using TagLib;

namespace RangeurMusique
{
    /// <summary>
    /// Formats que TagLib# 2.3 ne sait pas lire, ajoutés ici : TTA, OptimFROG, DSDIFF (.dff), Speex (.spx), FLAC dans Ogg (.oga).
    /// Tags lus et écrits (ID3/APE pour TTA et OptimFROG, ID3 pour DFF, commentaires Vorbis pour Speex et Ogg FLAC), durée et qualité lues.
    /// </summary>
    public static class Lecteurs
    {
        static bool fait;
        public static void Enregistrer()
        {
            if (fait) return; fait = true;
            FileTypes.Register(typeof(FichierTta));
            FileTypes.Register(typeof(FichierOfr));
            FileTypes.Register(typeof(FichierDff));
            FileTypes.Register(typeof(FichierSpx));
            TagLib.Ogg.Codec.AddCodecProvider(p =>
            {
                if (p.Count >= 8 && p.Mid(0, 8) == ByteVector.FromString("Speex   ", StringType.Latin1)) return new CodecSpeex();
                if (p.Count >= 13 && p[0] == 0x7F && p.Mid(1, 4) == ByteVector.FromString("FLAC", StringType.Latin1)) return new CodecOggFlac();
                return null;
            });
        }

        public class Audio : IAudioCodec, ILosslessAudioCodec
        {
            public TimeSpan Duration { get; set; }
            public MediaTypes MediaTypes => MediaTypes.Audio;
            public string Description { get; set; }
            public int AudioBitrate { get; set; }
            public int AudioSampleRate { get; set; }
            public int AudioChannels { get; set; }
            public int BitsPerSample { get; set; }
        }

        static int Debit(long octets, TimeSpan d) => d.TotalSeconds > 0 ? (int)(octets * 8 / d.TotalSeconds / 1000) : 0;

        // ---------------- TTA ----------------
        [SupportedMimeType("taglib/tta", "tta")]
        public class FichierTta : TagLib.NonContainer.File
        {
            public FichierTta(TagLib.File.IFileAbstraction a, ReadStyle s) : base(a, s) { }
            public FichierTta(string chemin, ReadStyle s) : base(chemin, s) { }
            public override Tag GetTag(TagTypes type, bool creer)
            {
                var t = (Tag as TagLib.NonContainer.Tag).GetTag(type);
                if (t != null || !creer) return t;
                switch (type)
                {
                    case TagTypes.Id3v1: return EndTag.AddTag(type, Tag);
                    case TagTypes.Id3v2: return StartTag.AddTag(type, Tag);
                    case TagTypes.Ape: return EndTag.AddTag(type, Tag);
                    default: return null;
                }
            }

            protected override Properties ReadProperties(long debut, long fin, ReadStyle style)
            {
                Seek(debut); var h = ReadBlock(22);
                if (h.Count < 22 || h.Mid(0, 3) != ByteVector.FromString("TTA", StringType.Latin1)) throw new CorruptFileException("en-tête TTA absent");
                int canaux = h.Mid(6, 2).ToUShort(false), bits = h.Mid(8, 2).ToUShort(false); uint freq = h.Mid(10, 4).ToUInt(false), ech = h.Mid(14, 4).ToUInt(false);
                var d = freq > 0 ? TimeSpan.FromSeconds((double)ech / freq) : TimeSpan.Zero;
                return new Properties(d, new Audio { Duration = d, Description = "TTA (sans perte)", AudioChannels = canaux, BitsPerSample = bits, AudioSampleRate = (int)freq, AudioBitrate = Debit(fin - debut, d) });
            }
        }

        // ---------------- OptimFROG ----------------
        [SupportedMimeType("taglib/ofr", "ofr")]
        public class FichierOfr : TagLib.NonContainer.File
        {
            public FichierOfr(TagLib.File.IFileAbstraction a, ReadStyle s) : base(a, s) { }
            public FichierOfr(string chemin, ReadStyle s) : base(chemin, s) { }
            public override Tag GetTag(TagTypes type, bool creer)
            {
                var t = (Tag as TagLib.NonContainer.Tag).GetTag(type);
                if (t != null || !creer) return t;
                switch (type)
                {
                    case TagTypes.Id3v1: return EndTag.AddTag(type, Tag);
                    case TagTypes.Id3v2: return StartTag.AddTag(type, Tag);
                    case TagTypes.Ape: return EndTag.AddTag(type, Tag);
                    default: return null;
                }
            }

            protected override Properties ReadProperties(long debut, long fin, ReadStyle style)
            {
                Seek(debut); var h = ReadBlock(22);
                if (h.Count < 22 || h.Mid(0, 4) != ByteVector.FromString("OFR ", StringType.Latin1)) throw new CorruptFileException("en-tête OptimFROG absent");
                long total = h.Mid(8, 4).ToUInt(false) | ((long)h.Mid(12, 2).ToUShort(false) << 32);
                int type = h[14], canaux = h[15] + 1; uint freq = h.Mid(16, 4).ToUInt(false);
                int bits = new[] { 8, 8, 16, 16, 24, 24, 32, 32 }[Math.Min(type, 7)];
                var d = freq > 0 && canaux > 0 ? TimeSpan.FromSeconds((double)total / canaux / freq) : TimeSpan.Zero;
                return new Properties(d, new Audio { Duration = d, Description = "OptimFROG (sans perte)", AudioChannels = canaux, BitsPerSample = bits, AudioSampleRate = (int)freq, AudioBitrate = Debit(fin - debut, d) });
            }
        }

        // ---------------- DSDIFF (.dff) : tags dans un bloc « ID3 » ----------------
        [SupportedMimeType("taglib/dff", "dff")]
        public class FichierDff : TagLib.File
        {
            TagLib.Id3v2.Tag tag; Properties props; long posId3 = -1, tailleId3; bool dansFrm8;
            public FichierDff(TagLib.File.IFileAbstraction a, ReadStyle s) : base(a) { Lire(); }
            public FichierDff(string chemin, ReadStyle s) : base(chemin) { Lire(); }

            void Lire()
            {
                Mode = AccessMode.Read;
                try
                {
                    var h = ReadBlock(16);
                    if (h.Count < 16 || h.Mid(0, 4) != "FRM8" || h.Mid(12, 4) != "DSD ") throw new CorruptFileException("en-tête DFF absent");
                    long finFrm = 12 + (long)h.Mid(4, 8).ToULong(true);
                    long p = 16; int canaux = 0; uint freq = 0; long octetsSon = 0; bool dst = false;
                    while (p + 12 <= Length)
                    {
                        Seek(p); var c = ReadBlock(12); var id = c.Mid(0, 4).ToString(StringType.Latin1); long t = (long)c.Mid(4, 8).ToULong(true);
                        if (t < 0 || t > Length - p - 12) t = Length - p - 12; // taille impossible : on s'arrête à la fin du fichier
                        if (id == "PROP")
                        {
                            long q = p + 16, fin = p + 12 + t;
                            while (q + 12 <= fin)
                            {
                                Seek(q); var s = ReadBlock(12); var sid = s.Mid(0, 4).ToString(StringType.Latin1); long st = (long)s.Mid(4, 8).ToULong(true);
                                if (sid == "FS  ") freq = ReadBlock(4).ToUInt(true);
                                else if (sid == "CHNL") canaux = ReadBlock(2).ToUShort(true);
                                if (st < 0 || st > fin - q - 12) break;
                                q += 12 + st + (st & 1);
                            }
                        }
                        else if (id == "DSD " || id == "DST ") { octetsSon = t; dst = id == "DST "; }
                        else if (id == "ID3 " && posId3 < 0) { posId3 = p; tailleId3 = 12 + t + (t & 1); dansFrm8 = p < finFrm; tag = new TagLib.Id3v2.Tag(ReadBlock((int)t)); TagTypesOnDisk = TagTypes.Id3v2; }
                        p += 12 + t + (t & 1);
                    }
                    TimeSpan d = freq > 0 && canaux > 0 && !dst ? TimeSpan.FromSeconds(octetsSon * 8.0 / canaux / freq) : TimeSpan.Zero;
                    props = new Properties(d, new Audio { Duration = d, Description = dst ? "DSD compressé (DST)" : "DSD", AudioChannels = canaux, AudioSampleRate = (int)freq, BitsPerSample = 1, AudioBitrate = Debit(octetsSon, d) });
                }
                finally { Mode = AccessMode.Closed; }
            }

            public override Tag Tag => tag ?? (tag = new TagLib.Id3v2.Tag());
            public override Properties Properties => props;
            public override Tag GetTag(TagTypes type, bool creer)
            {
                if (type != TagTypes.Id3v2) return null;
                if (tag == null && creer) tag = new TagLib.Id3v2.Tag();
                return tag;
            }
            public override void RemoveTags(TagTypes types) { if ((types & TagTypes.Id3v2) != 0) tag = new TagLib.Id3v2.Tag(); }
            public override void Save()
            {
                Mode = AccessMode.Write;
                try
                {
                    var rendu = tag == null || tag.IsEmpty ? new ByteVector() : tag.Render();
                    var bloc = new ByteVector();
                    if (rendu.Count > 0)
                    {
                        bloc.Add(ByteVector.FromString("ID3 ", StringType.Latin1)); bloc.Add(ByteVector.FromULong((ulong)rendu.Count, true)); bloc.Add(rendu);
                        if ((rendu.Count & 1) == 1) bloc.Add((byte)0);
                    }
                    Seek(4); long finFrm = 12 + (long)ReadBlock(8).ToULong(true);
                    if (posId3 >= 0 && dansFrm8) Insert(bloc, posId3, tailleId3);
                    else
                    {
                        if (posId3 >= 0) RemoveBlock(posId3, tailleId3); // bloc hors de FRM8 (non standard) : remis dedans
                        Insert(bloc, Math.Min(finFrm, Length), 0);
                    }
                    long total = Length;
                    Insert(ByteVector.FromULong((ulong)(total - 12), true), 4, 8);
                    TagTypesOnDisk = rendu.Count > 0 ? TagTypes.Id3v2 : TagTypes.None;
                }
                finally { Mode = AccessMode.Closed; }
            }
        }

        // ---------------- Speex : fichier Ogg (.spx) ----------------
        [SupportedMimeType("taglib/spx", "spx")]
        public class FichierSpx : TagLib.Ogg.File
        {
            public FichierSpx(TagLib.File.IFileAbstraction a, ReadStyle s) : base(a, s) { }
            public FichierSpx(string chemin, ReadStyle s) : base(chemin, s) { }
        }

        public class CodecSpeex : TagLib.Ogg.Codec, IAudioCodec
        {
            ByteVector commentaire; int freq, canaux, debit;
            public override string Description => "Speex";
            public override MediaTypes MediaTypes => MediaTypes.Audio;
            public override ByteVector CommentData => commentaire;
            public int AudioBitrate => debit > 0 ? debit / 1000 : 0;
            public int AudioSampleRate => freq;
            public int AudioChannels => canaux;
            public override bool ReadPacket(ByteVector p, int index)
            {
                if (index == 0) { freq = (int)p.Mid(36, 4).ToUInt(false); canaux = (int)p.Mid(48, 4).ToUInt(false); debit = (int)p.Mid(52, 4).ToUInt(false); return false; }
                commentaire = p; return true;
            }
            public override TimeSpan GetDuration(long premier, long dernier) => freq > 0 ? TimeSpan.FromSeconds((double)(dernier - premier) / freq) : TimeSpan.Zero;
            public override void SetCommentPacket(ByteVectorCollection paquets, TagLib.Ogg.XiphComment c)
            {
                var r = c.Render(false);
                if (paquets.Count > 1) paquets[1] = r; else paquets.Add(r);
            }
        }

        public class CodecOggFlac : TagLib.Ogg.Codec, IAudioCodec, ILosslessAudioCodec
        {
            ByteVector commentaire; int freq, canaux, bits, indexCommentaire = -1; bool fini;
            public override string Description => "FLAC (dans Ogg)";
            public override MediaTypes MediaTypes => MediaTypes.Audio;
            public override ByteVector CommentData => commentaire;
            public int AudioBitrate => 0;
            public int AudioSampleRate => freq;
            public int AudioChannels => canaux;
            public int BitsPerSample => bits;
            public override bool ReadPacket(ByteVector p, int index)
            {
                if (fini) return true;
                if (index == 0)
                {
                    // 0x7F « FLAC » version(2) nb d'en-têtes(2) « fLaC » + bloc STREAMINFO
                    var si = p.Mid(13 + 4);
                    freq = (si[10] << 12) | (si[11] << 4) | (si[12] >> 4); canaux = ((si[12] >> 1) & 7) + 1; bits = (((si[12] & 1) << 4) | (si[13] >> 4)) + 1;
                    return false;
                }
                int type = p[0] & 0x7F; bool dernier = (p[0] & 0x80) != 0;
                if (type == 4) { commentaire = p.Mid(4); indexCommentaire = index; }
                fini = dernier;
                return fini;
            }
            public override TimeSpan GetDuration(long premier, long dernier) => freq > 0 ? TimeSpan.FromSeconds((double)(dernier - premier) / freq) : TimeSpan.Zero;
            public override void SetCommentPacket(ByteVectorCollection paquets, TagLib.Ogg.XiphComment c)
            {
                var r = c.Render(false);
                var b = new ByteVector();
                int i = indexCommentaire >= 0 && indexCommentaire < paquets.Count ? indexCommentaire : -1;
                bool dernier = i >= 0 ? (paquets[i][0] & 0x80) != 0 : false;
                b.Add((byte)((dernier ? 0x80 : 0) | 4)); b.Add((byte)(r.Count >> 16)); b.Add((byte)(r.Count >> 8)); b.Add((byte)r.Count); b.Add(r);
                if (i >= 0) paquets[i] = b;
                else
                {
                    paquets.Insert(1, b);
                    // nombre d'en-têtes annoncé dans le premier paquet
                    var p0 = paquets[0]; int n = (p0[7] << 8) | p0[8];
                    if (n > 0) { n++; p0[7] = (byte)(n >> 8); p0[8] = (byte)n; }
                }
            }
        }
    }
}
