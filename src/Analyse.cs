using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace RangeurMusique
{
    public class Reglages
    {
        public string NomCompilations = "Various Artists";
        public string NomSansAlbum = "Inconnu";
        public bool SousDossiersDisques = true;
        public bool RenommerFichiers = false;   // option explicite, décochée par défaut
        public bool RetirerZeros = true;        // « 00 - Titre » → « Titre »
        public bool SupprimerDossiersVides = true;
        public bool Doublons = false;           // doublons de moindre qualité envoyés dans DossierDoublons (coché par défaut dans la fenêtre)
        public string DossierDoublons;          // ex. Bureau\Doublons musique
        public bool ReparerWav = false;         // WAV : tags des deux zones (INFO, ID3) réunis et réécrits proprement (coché dans la fenêtre)
        public bool ConvertirFlac = false;      // WAV convertis en FLAC (son identique vérifié) ; décoché par défaut
        public bool ReparerStructure = false;   // structure des fichiers contrôlée (tous formats) et réparée sans toucher au son (coché dans la fenêtre)
        public string DossierOriginauxStructure; // ex. Bureau\Fichiers d'origine
        public string DossierOriginauxWav;      // ex. Bureau\WAV d'origine : les WAV d'origine y sont rangés (annulable)
    }

    public class Analyse
    {
        public const string DossierInterne = "_RangeurMusique";
        public string Racine;
        public Reglages Reglages;
        public List<Fichier> Fichiers = new List<Fichier>();
        public List<Groupe> Groupes = new List<Groupe>();
        public List<string> Erreurs = new List<string>();
        public Dictionary<string, InfoDossier> Dossiers = new Dictionary<string, InfoDossier>(StringComparer.OrdinalIgnoreCase);

        public Analyse(string racine, Reglages r) { Racine = Path.GetFullPath(racine).TrimEnd('\\', '/'); Reglages = r; StructureLue = r.ReparerStructure; WavLus = r.ReparerWav || r.ConvertirFlac; }
        /// <summary>Ce que l'analyse a lu (les cases cochées après coup ne peuvent servir qu'après une nouvelle analyse).</summary>
        public readonly bool StructureLue, WavLus;

        public void Executer(IProgress<string> progres, CancellationToken stop)
        {
            progres?.Report("Inventaire des fichiers…");
            Inventorier(Racine, "", stop);
            int i = 0, nAudio = Fichiers.Count(f => f.EstAudio);
            foreach (var f in Fichiers.Where(f => f.EstAudio))
            {
                stop.ThrowIfCancellationRequested();
                if (++i % 50 == 0) progres?.Report($"Lecture des tags : {i} / {nAudio}");
                LireTags(f);
                if ((Reglages.ReparerWav || Reglages.ConvertirFlac) && f.Ext == ".wav") LireWav(f);
                if (Reglages.ReparerStructure && Structure.Gere(f.Ext)) LireStructure(f);
                Noms.LireNomFichier(Path.GetFileNameWithoutExtension(f.Nom), out f.NomPiste, out f.NomArtiste, out f.NomTitre);
            }
            progres?.Report("Regroupement par album…");
            foreach (var f in Fichiers) Info(f.DossierRel);
            Regrouper();
            SuivreLesCopains();
            NePasToucherSiDesaccordTags();
            DetecterFusionsDouteuses();
            // rien ne bouge pour cet album : il est rangé (les remarques restent visibles)
            foreach (var g in Groupes) if (!g.NePasToucher && g.Statut != Statut.Range && DejaAuBonEndroit(g)) g.Statut = Statut.Range;
        }

        /// <summary>Cherche sur MusicBrainz l'album des morceaux sans album, et crée un groupe par album trouvé.
        /// Ne change que la proposition de dossier : les fichiers et leurs tags ne sont pas modifiés.</summary>
        public (int trouves, int cherches, string erreur) ChercherAlbumsInconnus(IProgress<string> progres, CancellationToken stop)
        {
            var rech = new RechercheAlbum();
            var cibles = Groupes.Where(g => g.AlbumInconnu && !g.NePasToucher && g.Choix.Origine != "Personnalisé").ToList();
            int total = cibles.Sum(g => g.Pistes.Count), i = 0, trouves = 0;
            int id = Groupes.Count == 0 ? 0 : Groupes.Max(g => g.Id);
            foreach (var g in cibles)
            {
                var artiste = g.Choix.Artiste;
                var parAlbum = new Dictionary<string, (RechercheAlbum.Resultat r, List<Fichier> f)>();
                foreach (var f in g.Pistes.ToList())
                {
                    stop.ThrowIfCancellationRequested();
                    progres?.Report($"Recherche des albums sur MusicBrainz : {++i} / {total} ({trouves} trouvés)");
                    var art = f.TagArtisteAlbum ?? f.TagArtiste ?? artiste;
                    var titre = RechercheAlbum.TitrePropre(f.Titre ?? Path.GetFileNameWithoutExtension(f.Nom), art);
                    if (titre == null || art == null) continue;
                    var r = rech.Chercher(art, titre, stop);
                    if (r == null) continue;
                    trouves++;
                    var k = Noms.Cle(r.Album);
                    if (!parAlbum.ContainsKey(k)) parAlbum[k] = (r, new List<Fichier>());
                    parAlbum[k].f.Add(f);
                }
                foreach (var kv in parAlbum.Values)
                {
                    var ng = new Groupe { Id = ++id, DossierRel = g.DossierRel, Dossier = g.Dossier, Statut = Statut.AVerifier };
                    foreach (var f in kv.f) { g.Pistes.Remove(f); ng.Pistes.Add(f); f.Groupe = ng; }
                    var trouve = new Candidat { Origine = "Trouvé sur Internet", Artiste = artiste, Album = kv.r.Album };
                    ng.Candidats.Add(trouve);
                    ng.Candidats.Add(new Candidat { Origine = "Tags", Artiste = artiste, Album = Reglages.NomSansAlbum });
                    ng.Choix = trouve;
                    ng.Remarques.Add($"Album trouvé sur MusicBrainz : « {kv.r.Album} »" + (kv.r.Annee.Length > 0 ? $" ({kv.r.Annee})" : "") + $", {kv.r.Type} — à vérifier (les tags ne sont pas modifiés)");
                    Groupes.Add(ng);
                }
                if (parAlbum.Count > 0 && g.Pistes.Count > 0) g.Remarques.Add($"{g.Pistes.Count} morceau(x) sans album trouvé sur MusicBrainz");
                else if (parAlbum.Count == 0) g.Remarques.Add("Album introuvable sur MusicBrainz");
            }
            Groupes.RemoveAll(g => g.Pistes.Count == 0);
            return (trouves, total, rech.Erreurs > 0 ? $"{rech.Erreurs} recherches en échec ({rech.DerniereErreur})" : null);
        }

        /// <summary>Le dossier actuel correspond-il déjà à Artiste\Album choisi (même nom, à la casse près) ?</summary>
        public static bool DejaAuBonEndroit(Groupe g)
        {
            if (g.Choix == null) return true;
            var segs = g.Dossier.RelAlbum.Split(Noms.SepC);
            if (segs.Length != 2) return false;
            return Noms.CleArtiste(segs[0]) == Noms.CleArtiste(Noms.NomSur(g.Choix.Artiste))
                && Noms.Cle(Noms.RetirerFormat(segs[1])) == Noms.Cle(Noms.RetirerFormat(Noms.NomSur(g.Choix.Album)));
        }

        // ---------------- Inventaire ----------------

        void Inventorier(string dossier, string rel, CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            string[] fichiers, sousDossiers;
            try { fichiers = Directory.GetFiles(dossier); sousDossiers = Directory.GetDirectories(dossier); }
            catch (Exception e) { Erreurs.Add($"Dossier illisible (ignoré, rien n'y sera touché) : {dossier} — {e.Message}"); return; }
            foreach (var c in fichiers)
            {
                try
                {
                    var fi = new FileInfo(c);
                    var f = new Fichier
                    {
                        Chemin = fi.FullName, Nom = fi.Name, Ext = fi.Extension, Taille = fi.Length, Modif = fi.LastWriteTimeUtc,
                        DossierRel = rel, Rel = rel.Length == 0 ? fi.Name : rel + Noms.Sep + fi.Name
                    };
                    f.EstAudio = Noms.EstAudio(f.Ext);
                    Fichiers.Add(f);
                }
                catch (Exception e) { Erreurs.Add($"Fichier illisible (ignoré) : {c} — {e.Message}"); }
            }
            foreach (var d in sousDossiers)
            {
                var nom = Path.GetFileName(d);
                if (rel.Length == 0 && nom.Equals(DossierInterne, StringComparison.OrdinalIgnoreCase)) continue;
                try { if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0) { Erreurs.Add($"Lien/jonction ignoré : {d}"); continue; } }
                catch { }
                Inventorier(d, rel.Length == 0 ? nom : rel + Noms.Sep + nom, stop);
            }
        }

        void LireTags(Fichier f)
        {
            try
            {
                using (var t = TagLib.File.Create(new LectureSeule(f.Chemin), TagLib.ReadStyle.None))
                {
                    var tag = t.Tag;
                    f.TagArtisteAlbum = Propre(string.Join("/", tag.AlbumArtists ?? new string[0]));
                    f.TagArtiste = Propre(string.Join("/", tag.Performers ?? new string[0]));
                    f.TagAlbum = Propre(tag.Album);
                    f.TagPerformersBruts = tag.Performers ?? new string[0];
                    f.TagAlbumArtistsBruts = tag.AlbumArtists ?? new string[0];
                    f.TagAlbumBrut = tag.Album;
                    f.TagTitre = Propre(tag.Title);
                    f.TagTitreBrut = PlusieursTitres(t) ? null : tag.Title;
                    f.TagPiste = (int)Math.Min(tag.Track, 999);
                    f.TagDisque = (int)Math.Min(tag.Disc, 99);
                    f.TagAnnee = (int)tag.Year;
                    try
                    {
                        if (t.GetTag(TagLib.TagTypes.Id3v2) is TagLib.Id3v2.Tag id3 && id3.IsCompilation) f.TagCompil = true;
                        if (t.GetTag(TagLib.TagTypes.Apple) is TagLib.Mpeg4.AppleTag apple && apple.IsCompilation) f.TagCompil = true;
                        if (t.GetTag(TagLib.TagTypes.Xiph) is TagLib.Ogg.XiphComment x)
                        {
                            var v = x.GetFirstField("COMPILATION");
                            if (v == "1" || string.Equals(v, "true", StringComparison.OrdinalIgnoreCase)) f.TagCompil = true;
                        }
                    }
                    catch { }
                    // WAV avec seulement des tags RIFF INFO (sans ID3) : TagLib ne lit pas l'album (IPRD) et prend l'artiste (IART)
                    // pour un « artiste de l'album ». On lit ces champs comme les lisent JRiver, ffprobe, Windows.
                    try
                    {
                        if ((t.TagTypesOnDisk & TagLib.TagTypes.RiffInfo) != 0 && t.GetTag(TagLib.TagTypes.RiffInfo) is TagLib.Riff.InfoTag info)
                        {
                            string champ(string id) { var v = info.GetValuesAsStrings(TagLib.ByteVector.FromString(id, TagLib.StringType.Latin1)); return v == null ? null : Propre(string.Join("/", v)); }
                            var iprd = champ("IPRD"); var iart = champ("IART"); var inam = champ("INAM");
                            if (iprd != null && f.TagAlbum == null) f.TagAlbum = iprd;
                            if (iart != null && f.TagArtiste == null) { f.TagArtiste = iart; if (f.TagArtisteAlbum == iart) f.TagArtisteAlbum = null; }
                            if (inam != null && f.TagTitre == null) f.TagTitre = inam;
                            f.TagsRiffInfo = true; // jamais réécrits par le logiciel (TagLib les écrirait dans d'autres champs)
                        }
                    }
                    catch { }
                    // MKA écrits par ffmpeg (tags sans niveau) : TagLib prend ARTIST pour l'artiste de l'album et ignore ALBUM → on relit les champs bruts
                    try
                    {
                        if ((t.TagTypesOnDisk & TagLib.TagTypes.Matroska) != 0 && t.GetTag(TagLib.TagTypes.Matroska) is TagLib.Matroska.Tag mk && f.TagArtiste == null)
                        {
                            string brut(string cle) { var v = mk.Get(cle, null, true); return v == null || v.Length == 0 ? null : Propre(string.Join("/", v)); }
                            var art = brut("ARTIST"); var alb = brut("ALBUM"); var aa = brut("ALBUM_ARTIST") ?? brut("ALBUMARTIST");
                            if (art != null) { f.TagArtiste = art; f.TagPerformersBruts = new[] { art }; f.TagArtisteAlbum = aa; f.TagAlbumArtistsBruts = aa == null ? new string[0] : new[] { aa }; }
                            if (alb != null && f.TagAlbum == null) { f.TagAlbum = alb; f.TagAlbumBrut = alb; }
                            f.TagsMkaBruts = true; // non réécrits par le logiciel : TagLib les remettrait autrement
                        }
                    }
                    catch { }
                    // APE (WavPack, Monkey's, Musepack…) : « ALBUM ARTIST » est lu par TagLib, mais ffmpeg et d'autres écrivent « album_artist » ou « ALBUMARTIST »
                    try
                    {
                        if (f.TagArtisteAlbum == null && (t.TagTypesOnDisk & TagLib.TagTypes.Ape) != 0 && t.GetTag(TagLib.TagTypes.Ape) is TagLib.Ape.Tag ape)
                            foreach (var cle in new[] { "ALBUMARTIST", "album_artist", "ALBUM_ARTIST" })
                            {
                                var it = ape.GetItem(cle);
                                if (it != null && Propre(it.ToString()) is string v) { f.TagArtisteAlbum = v; break; }
                            }
                    }
                    catch { }
                }
                // « artiste de l'album » qui n'est que le nom de l'album (« Last Train Home (Original Soundtrack) ») : ce n'est pas un artiste, on l'ignore
                // (pas quand l'artiste lui-même porte ce nom : « Chopin / Chopin »)
                if (f.TagArtisteAlbum != null && f.TagAlbum != null && Noms.Cle(f.TagArtisteAlbum) == Noms.Cle(f.TagAlbum) && Noms.Cle(f.TagArtiste ?? "") != Noms.Cle(f.TagAlbum))
                    f.TagArtisteAlbum = null;
            }
            catch (Exception e) { f.ErreurTag = e.GetType().Name == "UnsupportedFormatException" ? "format non lu" : e.Message; }
        }

        /// <summary>WAV : les deux zones de tags lues en entier (toutes les versions ID3 empilées par le logiciel de tags, la zone INFO,
        /// les anciens ID3 cachés). Si le fichier doit être réparé, le rangement se fait sur les valeurs qui seront écrites.</summary>
        void LireStructure(Fichier f)
        {
            try
            {
                var d = Structure.Analyser(f.Chemin);
                if (d == null) return;
                if (d.Problemes.Count > 0) { f.StructProbleme = d.Texte; f.StructReparable = d.Reparable; }
                var ab = d.TexteAbimes;
                if (ab.Length > 0) f.StructAbime = ab;
            }
            catch (Exception e) { f.StructAbime = "structure illisible (" + e.Message + ")"; }
        }

        void LireWav(Fichier f)
        {
            try
            {
                var l = Wav.Lire(f.Chemin);
                if (l?.Fmt == null || l.Data == null) return;
                f.SonDouteux = l.SonDouteux;
                f.WavPcm = l.Pcm && !l.SonDouteux && l.Sons.Count == 1; // sinon du son pourrait manquer dans le FLAC
                f.WavAReparer = Wav.ARparer(l);
                if (f.WavAReparer == null) return;
                var v = l.Fusion;
                if (v.Artiste != null) { f.TagArtiste = Propre(v.Artiste); f.TagPerformersBruts = new[] { v.Artiste }; }
                if (v.ArtisteAlbum != null) { f.TagArtisteAlbum = Propre(v.ArtisteAlbum); f.TagAlbumArtistsBruts = new[] { v.ArtisteAlbum }; }
                else if (f.TagsRiffInfo) { f.TagArtisteAlbum = null; f.TagAlbumArtistsBruts = new string[0]; }
                if (v.Album != null) { f.TagAlbum = Propre(v.Album); f.TagAlbumBrut = v.Album; }
                if (v.Titre != null) { f.TagTitre = Propre(v.Titre); f.TagTitreBrut = v.Titre; }
                if (v.Piste > 0) f.TagPiste = Math.Min(v.Piste, 999);
                if (v.Annee != null && int.TryParse(v.Annee, out var an)) f.TagAnnee = an;
                f.ErreurTag = null;
                if (f.TagArtisteAlbum != null && f.TagAlbum != null && Noms.Cle(f.TagArtisteAlbum) == Noms.Cle(f.TagAlbum) && Noms.Cle(f.TagArtiste ?? "") != Noms.Cle(f.TagAlbum))
                    f.TagArtisteAlbum = null;
            }
            catch { f.WavAReparer = null; }
        }

        /// <summary>Fichier avec plusieurs champs titre : TagLib n'en garderait qu'un en l'écrivant, on n'y touche donc pas.</summary>
        static bool PlusieursTitres(TagLib.File t)
        {
            if (t.GetTag(TagLib.TagTypes.Xiph) is TagLib.Ogg.XiphComment x && x.GetField("TITLE").Length > 1) return true;
            if (t.GetTag(TagLib.TagTypes.Id3v2) is TagLib.Id3v2.Tag id3)
            {
                var l = id3.GetFrames<TagLib.Id3v2.TextInformationFrame>("TIT2").ToList();
                if (l.Count > 1 || l.Any(c => c.Text.Length > 1)) return true;
            }
            if (t.GetTag(TagLib.TagTypes.Ape) is TagLib.Ape.Tag ape && ape.GetItem("Title") is TagLib.Ape.Item it && it.ToStringArray().Length > 1) return true;
            return false;
        }

        static string Propre(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            s = s.Replace("\0", "").Trim();
            return s.Length == 0 ? null : s;
        }

        // ---------------- Lecture des dossiers ----------------

        public InfoDossier Info(string rel)
        {
            if (Dossiers.TryGetValue(rel, out var deja)) return deja;
            var info = new InfoDossier { Rel = rel };
            var segs = rel.Length == 0 ? new List<string>() : rel.Split(Noms.SepC).ToList();
            // sous-dossiers techniques en bout : FLAC, MP3, CD 1, Disc 2…
            while (segs.Count > 0)
            {
                var der = segs[segs.Count - 1];
                if (Noms.EstDossierFormat(der)) { if (info.SousFormat == null) info.SousFormat = der.Trim(); segs.RemoveAt(segs.Count - 1); continue; }
                if (Noms.EstDossierDisque(der, out int dq)) { if (info.Disque == 0) info.Disque = dq; segs.RemoveAt(segs.Count - 1); continue; }
                // « CD 1 - Greatest Hits » ou « Disc 1 [1979-1987] » en dernier niveau
                break;
            }
            info.RelAlbum = string.Join(Noms.Sep, segs);
            if (segs.Count == 1)
            {
                var seg = segs[0];
                var sansDq = Noms.RetirerDisque(seg, out int dq0);
                if (dq0 > 0) { if (info.Disque == 0) info.Disque = dq0; seg = sansDq; }
                if (dq0 == 0 && Noms.CouperArtisteAlbum(seg, out var a, out var b))
                {
                    info.Artiste = Noms.NettoyerArtisteDossier(a);
                    info.Album = Noms.NettoyerDossier(b);
                    info.AlbumBrut = info.Album;
                }
                else if (dq0 > 0) { info.Album = Noms.NettoyerDossier(seg); info.AlbumBrut = info.Album; }
                // sinon : dossier unique ambigu (artiste OU album), tranché avec les tags
            }
            else if (segs.Count >= 2)
            {
                var art = segs[segs.Count - 2];
                var alb = segs[segs.Count - 1];
                var sansDq = Noms.RetirerDisque(alb, out int dq1);
                if (dq1 > 0) { alb = sansDq; if (info.Disque == 0) info.Disque = dq1; }
                info.AlbumBrut = alb.Trim();
                info.Artiste = Noms.NettoyerArtisteDossier(art);
                // « Chopin / Chopin - Nocturnes » : on retire l'artiste répété devant l'album (égalité stricte)
                if (Noms.CouperArtisteAlbum(alb, out var a2, out var b2) && Noms.CleArtiste(Noms.NettoyerArtisteDossier(a2)) == Noms.CleArtiste(info.Artiste)) alb = b2;
                info.Album = Noms.NettoyerDossier(alb);
            }
            if (info.Album != null)
            {
                if (Noms.EstGenerique(info.Album)) { info.Album = null; info.AlbumBrut = null; info.AlbumGenerique = true; }
            }
            if (info.Artiste != null && Noms.EstGenerique(info.Artiste)) info.Artiste = null;
            Dossiers[rel] = info;
            return info;
        }

        public string SegmentUnique(InfoDossier d)
        {
            if (string.IsNullOrEmpty(d.RelAlbum) || d.RelAlbum.Contains(Noms.Sep)) return null;
            return d.RelAlbum;
        }

        // ---------------- Regroupement et propositions ----------------

        void Regrouper()
        {
            var parDossier = Fichiers.Where(f => f.EstAudio).GroupBy(f => f.DossierRel, StringComparer.OrdinalIgnoreCase);
            int id = 0;
            foreach (var gd in parDossier)
            {
                var info = Info(gd.Key);
                // un dossier peut contenir plusieurs albums (fichiers en vrac) : on sépare par album des tags,
                // et, sans album, par artiste
                var sousGroupes = gd.GroupBy(f =>
                {
                    var alb = Noms.RetirerDisque(f.TagAlbum, out _);
                    var k = Noms.Cle(alb);
                    if (k.Length > 0) return "A:" + k;
                    return "R:" + Noms.CleArtiste(f.TagArtisteAlbum ?? f.TagArtiste ?? f.NomArtiste);
                });
                var sg = sousGroupes.ToList();
                // Si l'album est connu pour certains fichiers et pas d'autres dans un vrai dossier d'album, on les garde ensemble
                if (sg.Count > 1 && info.Album != null && sg.Count(g => g.Key.StartsWith("A:")) == 1)
                {
                    var principal = sg.First(g => g.Key.StartsWith("A:"));
                    var cleArt = Noms.CleArtiste(principal.Select(f => f.TagArtisteAlbum ?? f.TagArtiste).FirstOrDefault(x => x != null));
                    var fusion = sg.Where(g => g == principal || (g.Key.StartsWith("R:") && (g.Key == "R:" || g.Key == "R:" + cleArt))).ToList();
                    if (fusion.Count > 1)
                    {
                        var g0 = new Groupe { Id = ++id, DossierRel = gd.Key, Dossier = info };
                        foreach (var g in fusion) g0.Pistes.AddRange(g);
                        Groupes.Add(g0);
                        sg = sg.Except(fusion).ToList();
                    }
                }
                foreach (var g in sg)
                {
                    var gr = new Groupe { Id = ++id, DossierRel = gd.Key, Dossier = info };
                    gr.Pistes.AddRange(g);
                    Groupes.Add(gr);
                }
            }
            foreach (var g in Groupes) { foreach (var f in g.Pistes) f.Groupe = g; Proposer(g); }

        }

        /// <summary>Quelques morceaux d'un dossier d'album disent un autre album (ou un autre nom d'artiste) que tous les autres :
        /// on suit la majorité du dossier (« les copains »). Proposé, pas imposé : l'album passe « À vérifier » et « Tags » reste au choix.</summary>
        void SuivreLesCopains()
        {
            foreach (var parDossier in Groupes.Where(g => g.Choix != null).GroupBy(g => g.DossierRel, StringComparer.OrdinalIgnoreCase).ToList())
            {
                var gs = parDossier.ToList();
                if (gs.Count < 2 || parDossier.Key.Length == 0) continue;
                int total = gs.Sum(g => g.Pistes.Count);
                var maj = gs.OrderByDescending(g => g.Pistes.Count).First();
                // une vraie majorité (au moins 2/3 du dossier et 3 morceaux), avec un vrai nom d'album
                var choixMaj = maj.Choix;
                if (maj.Pistes.Count < 3 || maj.Pistes.Count * 3 < total * 2 || maj.AlbumInconnu || Noms.EstGenerique(choixMaj.Album)) continue;
                if (maj.EstCompilation) continue;
                foreach (var g in gs.Where(x => x != maj))
                {
                    var c = g.Choix;
                    bool memeArtiste = Noms.CleArtiste(c.Artiste) == Noms.CleArtiste(choixMaj.Artiste)
                        || g.Pistes.Any(f => Noms.CleArtiste(f.TagArtisteAlbum ?? f.TagArtiste) == Noms.CleArtiste(choixMaj.Artiste));
                    // l'artiste écrit autrement (« Police » / « The Police », « ASM » / « A.S.M ») compte aussi comme le même
                    if (!memeArtiste && Noms.Concordent(c.Artiste, choixMaj.Artiste)) memeArtiste = true;
                    if (!memeArtiste) continue; // un autre artiste rangé là (compilation, featuring…) : pas touché
                    if (Noms.CleArtiste(c.Artiste) == Noms.CleArtiste(choixMaj.Artiste) && Noms.Cle(c.Album) == Noms.Cle(choixMaj.Album)) continue;
                    var copains = new Candidat { Origine = "Copains du dossier", Artiste = choixMaj.Artiste, Album = choixMaj.Album };
                    // même album, autre édition (« Grand National (Bonus Disc) », « Three (Australian Edition) ») : rangé avec les copains par défaut,
                    // sans toucher au tag album (la précision d'édition est gardée) ; ce n'est pas un désaccord
                    if (Noms.Cle(Noms.SansEdition(c.Album)) == Noms.Cle(choixMaj.Album) || Noms.Cle(Noms.SansEdition(c.Album)) == Noms.Cle(Noms.SansEdition(choixMaj.Album)))
                    {
                        g.Candidats.Insert(0, copains);
                        g.Remarques.Insert(0, $"Même album que les {maj.Pistes.Count} autres morceaux du dossier, autre édition (« {c.Album} ») : rangé avec eux dans « {choixMaj.Album} », tag album inchangé ; « Tags » le sépare");
                        g.Choix = copains;
                        continue;
                    }
                    g.Candidats.Insert(0, copains);
                    g.Remarques.Insert(0, $"{maj.Pistes.Count} des {total} morceaux de ce dossier disent « {choixMaj.Artiste} / {choixMaj.Album} » : « Copains du dossier » le range avec eux (tag album mis pareil), « Tags » le sépare");
                    g.Choix = null;
                    g.AlbumCopains = Noms.Majuscules(Noms.PlusFrequent(maj.Pistes.Select(f => f.TagAlbum).ToList(), Noms.Cle, out _, out _));
                    g.Statut = Statut.AVerifier;
                    g.Majoritaire = maj;
                }
                // tout l'album : si des pistes ne sont pas d'accord avec leurs tags, le reste de l'album du dossier n'est pas touché non plus
                if (gs.Any(x => x.Majoritaire == maj))
                {
                    maj.Choix = null; maj.Statut = Statut.AVerifier;
                    maj.Remarques.Insert(0, $"{total - maj.Pistes.Count} pistes de ce dossier ont un autre album dans leurs tags : « ne pas toucher » par défaut pour tout l'album (choisis une proposition pour le ranger)");
                }
            }
        }

        /// <summary>Si la proposition ne correspond pas aux tags d'une seule des pistes (artiste ou album), tout l'album est sur « ne pas toucher » par défaut.
        /// Les propositions restent au choix.</summary>
        void NePasToucherSiDesaccordTags()
        {
            foreach (var g in Groupes.Where(x => x.Choix != null && x.Choix.Origine != "Personnalisé"))
            {
                var c = g.Choix;
                int n = g.Pistes.Count;
                string ko = null;
                string Combien(int k) => k == n ? (n == 1 ? "la piste a" : $"les {n} pistes ont") : k == 1 ? $"1 des {n} pistes a" : $"{k} des {n} pistes ont";
                // la proposition irait contre les tags artiste / album
                // une piste est d'accord si son artiste OU son artiste d'album correspond (un seul « artiste de l'album » différent ne suffit pas)
                bool artOk(string a) => a == null || Noms.EstGenerique(a) || Noms.CleArtiste(a) == Noms.CleArtiste(c.Artiste) || Noms.Concordent(a, c.Artiste);
                var artKo = g.EstCompilation ? new List<string>() : g.Pistes
                    .Where(f => !artOk(Noms.SansFeat(f.TagArtiste)) && !artOk(f.TagArtisteAlbum) || (f.TagArtiste == null && !artOk(f.TagArtisteAlbum)) || (f.TagArtisteAlbum == null && !artOk(Noms.SansFeat(f.TagArtiste))))
                    .Select(f => f.TagArtisteAlbum ?? Noms.SansFeat(f.TagArtiste)).ToList();
                var albKo = g.Pistes.Select(f => RetirerNumero(Noms.RetirerDisque(f.TagAlbum, out _), f.Disque))
                    .Where(a => a != null && !Noms.EstGenerique(a) && Noms.Cle(Noms.RetirerFormat(a)) != Noms.Cle(Noms.RetirerFormat(c.Album))
                        && Noms.Cle(Noms.SansEdition(a)) != Noms.Cle(Noms.SansEdition(c.Album))   // autre édition du même album
                        && Noms.Cle(a) != Noms.CleArtiste(c.Artiste)).ToList();                    // album = nom de l'artiste (« Chopin ») : ne dit rien
                if (artKo.Count > 0)
                    ko = $"{Combien(artKo.Count)} l'artiste « {Noms.PlusFrequent(artKo, Noms.CleArtiste, out _, out _)} » dans les tags, la proposition dit « {c.Artiste} »";
                else if (albKo.Count > 0)
                    ko = $"{Combien(albKo.Count)} l'album « {Noms.PlusFrequent(albKo, Noms.Cle, out _, out _)} » dans les tags, la proposition dit « {c.Album} »";
                // tags ≠ dossier actuel
                else if (c.Origine != "Copains du dossier" && g.Remarques.Any(r => r.StartsWith("Désaccord tags / dossier")))
                    ko = $"le dossier actuel « {g.DossierActuelAffiche} » ne dit pas comme les tags";
                else
                {
                    // tags ≠ nom du fichier : seulement l'artiste écrit dans le nom (le titre et le numéro ne comptent pas)
                    // artiste des tags = nom de l'œuvre (« Alan Wake » / album « Alan Wake II OST ») : le nom du fichier donne l'interprète, pas un désaccord
                    var nomKo = g.Pistes.Where(f => DesaccordNomFichier(f) != null && !ArtisteEstLOeuvre(f)).ToList();
                    if (nomKo.Count > 0)
                        ko = $"{Combien(nomKo.Count)} un autre artiste dans le nom du fichier que dans les tags (ex. « {nomKo[0].Nom} », tags : « {nomKo[0].TagArtisteAlbum ?? nomKo[0].TagArtiste} »)";
                }
                if (ko == null) continue;
                g.Choix = null; g.Statut = Statut.AVerifier;
                g.Remarques.Insert(0, $"Pas d'accord avec les tags : {ko}. « Ne pas toucher » par défaut, choisis une proposition pour le ranger");
            }
        }

        /// <summary>Le nom du fichier contient un artiste (« Artiste - Titre ») qui ne correspond à rien dans les tags ? (null = d'accord ou rien à comparer)</summary>
        static string DesaccordNomFichier(Fichier f)
        {
            if (f.ErreurTag != null || f.NomArtiste == null || f.NomArtiste.Count(char.IsLetter) < 2) return null;
            var ka = Noms.CleArtiste(f.NomArtiste);
            bool connu = new[] { f.TagArtiste, f.TagArtisteAlbum, f.TagAlbum, f.TagTitre }.Any(x => x != null &&
                (Noms.Concordent(f.NomArtiste, x) || Noms.Cle(x).Contains(ka) || Noms.CleArtiste(x) == ka || MotsCommuns(f.NomArtiste, x)));
            // l'artiste des tags figure ailleurs dans le nom (« 16-Just Say Eyes - The Cure - The Best Of ») : d'accord
            var tagArt = Noms.CleArtiste(f.TagArtisteAlbum ?? f.TagArtiste);
            if (tagArt.Length >= 3 && Noms.Cle(Path.GetFileNameWithoutExtension(f.Nom)).Contains(tagArt)) connu = true;
            if (!connu && (f.TagArtiste != null || f.TagArtisteAlbum != null)) return f.NomArtiste;
            return null;
        }

        /// <summary>L'artiste des tags n'est que le nom de l'album (jeu, film : « The Last Of Us » / « The Last of Us Original Soundtrack »).</summary>
        static bool ArtisteEstLOeuvre(Fichier f)
        {
            var art = MotsSignificatifs(f.TagArtisteAlbum ?? f.TagArtiste);
            var alb = MotsSignificatifs(f.TagAlbum);
            return art.Count > 0 && alb.Count > 0 && art.All(w => alb.Any(x => MemeMot(w, x)));
        }

        static readonly System.Text.RegularExpressions.Regex RxTitreVide = new System.Text.RegularExpressions.Regex(@"^(piste|track|titre|pista|audio\s*track)\s*\d+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        /// <summary>Au moins 80 % des mots du plus court se retrouvent dans l'autre (« Losing My Life LIVE Warped Tour 2018 » / « … (LIVE At Warped Tour 2018) »).</summary>
        static bool MotsCommuns(string a, string b)
        {
            HashSet<string> mots(string x) => new HashSet<string>(System.Text.RegularExpressions.Regex.Split(x ?? "", @"[^\p{L}\p{N}]+").Select(Noms.Cle).Where(w => w.Length > 0));
            var ma = mots(a); var mb = mots(b);
            if (ma.Count == 0 || mb.Count == 0) return false;
            var petit = ma.Count <= mb.Count ? ma : mb; var grand = petit == ma ? mb : ma;
            return petit.Count(w => grand.Any(x => MemeMot(w, x))) * 5 >= petit.Count * 4;
        }

        /// <summary>Même mot à une faute près : pluriel (ramoneur / ramoneurs), lettre inversée, en trop ou manquante (mehnir / menhir).</summary>
        static bool MemeMot(string a, string b)
        {
            if (a == b) return true;
            string sing(string w) => w.Length > 3 && w.EndsWith("s") ? w.Substring(0, w.Length - 1) : w;
            a = sing(a); b = sing(b);
            if (a == b) return true;
            if (Math.Min(a.Length, b.Length) < 4 || Math.Abs(a.Length - b.Length) > 1) return false;
            // distance de Damerau-Levenshtein ≤ 1
            int n = a.Length, m = b.Length;
            var d = new int[n + 1, m + 1];
            for (int i = 0; i <= n; i++) d[i, 0] = i;
            for (int j = 0; j <= m; j++) d[0, j] = j;
            for (int i = 1; i <= n; i++)
                for (int j = 1; j <= m; j++)
                {
                    int c = a[i - 1] == b[j - 1] ? 0 : 1;
                    d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + c);
                    if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
                }
            return d[n, m] <= 1;
        }

        static readonly System.Text.RegularExpressions.Regex RxNumFin = new System.Text.RegularExpressions.Regex(@"\s*[\(\[](\d{1,2})[\)\]]\s*$");
        /// <summary>« Gold (3) » quand le disque vaut 3 : le (3) est le numéro du disque, pas le nom de l'album.</summary>
        static string RetirerNumero(string album, int disque)
        {
            if (album == null || disque <= 0) return album;
            var m = RxNumFin.Match(album);
            if (m.Success && m.Index > 0 && int.Parse(m.Groups[1].Value) == disque) return album.Substring(0, m.Index).Trim();
            return album;
        }

        static readonly HashSet<string> MotsVides = new HashSet<string> { "the", "le", "la", "les", "a", "an", "of", "de", "du", "des", "and", "et",
            "ost", "soundtrack", "original", "officiel", "official", "game", "video", "music", "musique", "score", "motion", "picture",
            "deluxe", "edition", "version", "remastered", "album", "cd", "disc", "disque", "flac", "mp3", "wav", "aiff", "m4a", "alac", "aac",
            "kbps", "320", "320kbps", "24bit", "16bit", "vinyl", "hires", "vbr", "cbr", "ogg", "wma", "dsd", "dsf", "dff", "sacd", "wavpack" };
        static readonly Dictionary<string, string> Nombres = new Dictionary<string, string> { { "one", "1" }, { "two", "2" }, { "three", "3" }, { "four", "4" }, { "five", "5" }, { "un", "1" }, { "deux", "2" }, { "trois", "3" } };
        static HashSet<string> MotsSignificatifs(string x)
        {
            var r = new HashSet<string>();
            foreach (var w0 in System.Text.RegularExpressions.Regex.Split(x ?? "", @"[^\p{L}\p{N}]+"))
            {
                var w = Noms.Cle(w0);
                if (w.Length == 0 || (w.Length < 2 && !char.IsDigit(w[0])) || MotsVides.Contains(w)) continue;
                if (System.Text.RegularExpressions.Regex.IsMatch(w, @"^(19|20)\d\d$")) continue; // année
                r.Add(Nombres.TryGetValue(w, out var n) ? n : w);
            }
            return r;
        }

        /// <summary>Le nom du dossier dit-il la même chose que les tags, même découpé autrement ?
        /// (« A Plague Tale - Innocence (Deluxe) » = album « A Plague Tale: Innocence (Deluxe Edition) », pas un artiste « A Plague Tale »)</summary>
        static bool DossierDitPareil(InfoDossier d, Candidat c, List<Fichier> pistes)
        {
            // le dossier d'album lui-même (le dernier niveau), sans les dossiers parents (« … DISCOGRAPHY [CHANNEL NEO] »)
            var i = d.RelAlbum.LastIndexOf(Noms.SepC);
            var dossier = MotsSignificatifs(i < 0 ? d.RelAlbum : d.RelAlbum.Substring(i + 1));
            // dernier niveau sans mot utile (« OST », « Game Soundtrack ») : on regarde le niveau au-dessus
            if (dossier.Count == 0 && i > 0) { var parent = d.RelAlbum.Substring(0, i); int k = parent.LastIndexOf(Noms.SepC); dossier = MotsSignificatifs(k < 0 ? parent : parent.Substring(k + 1)); }
            var album = MotsSignificatifs(c.Album);
            var tags = new HashSet<string>(album);
            tags.UnionWith(MotsSignificatifs(c.Artiste));
            foreach (var f in pistes.Take(50)) { tags.UnionWith(MotsSignificatifs(f.TagArtiste)); tags.UnionWith(MotsSignificatifs(f.TagArtisteAlbum)); }
            if (album.Count == 0 || dossier.Count == 0) return false;
            // l'album des tags se retrouve dans le chemin du dossier, et le dossier ne contient presque rien d'autre que artiste + album
            // l'album peut être écrit au niveau au-dessus (« Pathologic 2 Soundtrack\Theodor Bastard » = Album\Artiste)
            var chemin = new HashSet<string>(dossier);
            if (i > 0) { var parent = d.RelAlbum.Substring(0, i); int k = parent.LastIndexOf(Noms.SepC); chemin.UnionWith(MotsSignificatifs(k < 0 ? parent : parent.Substring(k + 1))); }
            bool albumDansDossier = album.Count(w => chemin.Any(x => MemeMot(w, x))) * 5 >= album.Count * 4;
            bool dossierDansTags = dossier.Count(w => tags.Any(x => MemeMot(w, x))) * 3 >= dossier.Count * 2;
            if (albumDansDossier && dossierDansTags) return true;
            // l'un précise l'autre sans le contredire : « [2000] JBT [EP] » / « JBT », « Live at St. Gallen (Live Album) » / « Live at St. Gallen 7.3.05 »,
            // « The Last of Us Ost\Bonus In-game Tracks » / « The Last of Us Original Soundtrack ».
            // Pas quand l'album des tags n'est que le nom de l'artiste (« Chopin » pour 16 volumes) : là le dossier en dit vraiment plus.
            var artiste = MotsSignificatifs(c.Artiste);
            bool albumNEstQueLArtiste = album.All(w => artiste.Any(x => MemeMot(w, x)));
            return !albumNEstQueLArtiste && (albumDansDossier || dossierDansTags);
        }

        static bool ArtisteValable(string a) => a != null && a.Count(char.IsLetter) >= 2;

        void Proposer(Groupe g)
        {
            var p = g.Pistes;
            var d = g.Dossier;
            int n = p.Count;

            // --- Artiste d'après les tags ---
            string artTag = null; bool artIncertain = false;
            var aa = Noms.PlusFrequent(p.Select(f => f.TagArtisteAlbum), Noms.CleArtiste, out int nbAA, out _);
            int nCompil = p.Count(f => f.TagCompil);
            if (aa != null && nbAA * 2 >= n) artTag = Noms.EstGenerique(aa) ? null : aa;
            if (artTag == null)
            {
                var arts = p.Select(f => Noms.SansFeat(f.TagArtiste)).ToList();
                var a = Noms.PlusFrequent(arts, Noms.Cle, out int nbA, out int nbCles);
                if (a != null)
                {
                    if (nbCles <= 1) artTag = a;
                    else if (nCompil * 2 >= n) { artTag = Reglages.NomCompilations; g.Remarques.Add($"Compilation ({nbCles} artistes, marquée compilation dans les tags)"); }
                    else if (nbA * 10 >= n * 6) { artTag = a; artIncertain = true; g.PistesEnDesaccord = true; g.Remarques.Add($"{nbCles} artistes différents, « {a} » majoritaire ({nbA}/{n})"); }
                    else { artTag = Reglages.NomCompilations; artIncertain = true; g.Remarques.Add($"{nbCles} artistes différents sans « artiste de l'album » : compilation ?"); }
                }
            }
            string artNom = Noms.PlusFrequent(p.Select(f => f.NomArtiste).Where(ArtisteValable), Noms.CleArtiste, out _, out _);

            // --- Album d'après les tags ---
            var albums = p.Select(f => { var s = Noms.RetirerDisque(f.TagAlbum, out int dq); f.Disque = f.TagDisque > 1 ? f.TagDisque : dq > 0 ? dq : d.Disque > 0 ? d.Disque : f.TagDisque; return RetirerNumero(s, f.Disque); });
            string albTag = Noms.PlusFrequent(albums.ToList(), Noms.Cle, out _, out _);
            if (albTag != null && Noms.EstGenerique(albTag)) albTag = null;

            // --- Ce que dit le dossier ---
            string artDos = d.Artiste, albDos = d.Album;
            var unique = SegmentUnique(d);
            if (unique != null && artDos == null)
            {
                // dossier unique sans « - » : c'est l'artiste ou l'album ?
                var u = Noms.NettoyerArtisteDossier(unique);
                if (artTag != null && Noms.Concordent(u, artTag)) artDos = u;
                else if (albTag != null && Noms.Concordent(u, albTag)) albDos = Noms.NettoyerDossier(unique);
                else if (albTag == null) artDos = u;
                else albDos = Noms.NettoyerDossier(unique);
            }

            // compilation (plusieurs artistes sans artiste de l'album) : rangée dans « Various Artists » (sert à finir les tags)
            if (artTag == Reglages.NomCompilations) g.EstCompilation = true;

            // album des tags = juste le nom de l'artiste (« Chopin » pour tous les volumes) alors que le dossier donne un vrai nom d'album :
            // c'est comme un album absent des tags, on prend celui du dossier (le tag n'est pas modifié)
            if (albTag != null && artTag != null && Noms.Cle(albTag) == Noms.CleArtiste(artTag) && albDos != null && Noms.Cle(albDos) != Noms.Cle(albTag)
                && !Noms.EstDossierFormat(albDos) && MotsSignificatifs(albDos).Count > 0)   // pas « Soundtrack », « OST » seuls
            {
                if (d.AlbumBrut != null) albDos = d.AlbumBrut; // nom du dossier tel quel : « Chopin - Complete Piano Music, Volume 1 » ne bouge pas
                g.Remarques.Add($"L'album des tags est juste le nom de l'artiste (« {albTag} ») : album lu dans le nom du dossier");
                albTag = null;
            }

            // --- Candidats ---
            bool dossierADeuxNiveaux = d.RelAlbum.Contains(Noms.Sep);
            string artProp = artTag ?? (dossierADeuxNiveaux ? artDos : null) ?? artNom ?? artDos;
            string albProp = albTag ?? albDos ?? Reglages.NomSansAlbum;
            g.AlbumInconnu = albTag == null && albDos == null;
            var cTags = artProp != null ? new Candidat { Origine = "Tags", Artiste = artProp, Album = albProp } : null;
            if (cTags != null)
            {
                if (artTag == null) g.Remarques.Add(artProp == artDos ? "Pas d'artiste dans les tags : artiste lu dans le nom du dossier" : "Pas d'artiste dans les tags : artiste lu dans le nom des fichiers");
                if (albTag == null) g.Remarques.Add(albDos != null ? "Pas d'album dans les tags : album lu dans le nom du dossier" : "Pas d'album dans les tags");
                g.Candidats.Add(cTags);
            }
            Candidat cDos = null;
            if (artDos != null && (albDos != null || d.AlbumGenerique))
            {
                cDos = new Candidat { Origine = "Dossier actuel", Artiste = artDos, Album = (albDos != null ? (d.AlbumBrut ?? albDos) : null) ?? Reglages.NomSansAlbum };
                if (cTags == null || !Noms.Cle(cTags.Artiste).Equals(Noms.Cle(cDos.Artiste)) || !Noms.Cle(cTags.Album).Equals(Noms.Cle(cDos.Album)))
                    g.Candidats.Add(cDos);
            }

            if (cTags == null && cDos == null)
            {
                g.Statut = Statut.InfosManquantes;
                g.Remarques.Add("Ni tags, ni nom de fichier, ni dossier exploitables : laissé en place (tu peux saisir artiste/album)");
                g.Choix = null;
                return;
            }
            g.Choix = cTags ?? cDos;

            // --- Statut : l'emplacement actuel correspond-il ? ---
            var c = g.Choix;
            var relVoulu = Noms.NomSur(c.Artiste) + Noms.Sep + Noms.NomSur(c.Album);
            bool artOk = artDos == null || Noms.Concordent(artDos, c.Artiste) || (g.EstCompilation && !artIncertain);
            bool albOk = albDos == null || Noms.Concordent(albDos, c.Album);
            if (string.Equals(d.RelAlbum, relVoulu, StringComparison.OrdinalIgnoreCase))
                g.Statut = artIncertain ? Statut.AVerifier : Statut.Range;
            else if (artDos == null && albDos == null)
            {
                g.Statut = artIncertain ? Statut.AVerifier : Statut.ADeplacer;
                if (g.DossierRel.Length == 0) g.Remarques.Add("Fichiers en vrac à la racine");
            }
            else if ((artOk && albOk) || DossierDitPareil(d, c, p))
            {
                g.Statut = artIncertain ? Statut.AVerifier : Statut.ADeplacer;
                g.Remarques.Add("Même artiste et album, nom de dossier différent");
            }
            else
            {
                g.Statut = Statut.AVerifier;
                var quoi = !artOk && !albOk ? "artiste et album" : !artOk ? "artiste" : "album";
                g.Remarques.Add($"Désaccord tags / dossier sur l'{quoi}");
            }

            // Album des tags = nom de l'artiste alors que le dossier dit autre chose (ex. « Chopin / Chopin » pour tous les volumes)
            if (albTag != null && artTag != null && Noms.Cle(albTag) == Noms.CleArtiste(artTag) && albDos != null && Noms.Cle(albDos) != Noms.Cle(albTag) && cDos != null)
            {
                // proposé seulement : par défaut on suit les tags (identiques sur toutes les pistes)
                g.Candidats.Insert(1, new Candidat { Origine = "Tags + album du dossier", Artiste = artTag, Album = d.AlbumBrut ?? albDos });
                g.Statut = Statut.AVerifier;
                g.Remarques.Add("L'album des tags porte juste le nom de l'artiste : « Tags + album du dossier » possible");
            }
        }

        /// <summary>Repère les albums qui se mélangeraient : albums différents sous le même nom (mêmes numéros de piste,
        /// titres différents) ou plusieurs exemplaires du même album (mêmes titres, même format).
        /// Par défaut on les garde séparés ; l'utilisateur peut choisir de les réunir.</summary>
        static readonly System.Text.RegularExpressions.Regex RxNumTitre = new System.Text.RegularExpressions.Regex(@"^\d{1,3}\s*[-._)]?\s+");
        /// <summary>Titre comparable : sans le numéro de piste parfois collé devant (« 01 Hazardous Environments »).</summary>
        static string CleTitre(Fichier f) => CleSansNumero(TitreSansPrefixe(f, f.Titre ?? System.IO.Path.GetFileNameWithoutExtension(f.Nom)));

        /// <summary>Titre sans ce qui est parfois écrit devant : numéro de piste, puis « Artiste - » ou « Album - »
        /// (« 01 Pathologic 2 OST - Plague Awake Here » = « Plague Awake Here » pour un album « Pathologic 2 »).</summary>
        public static string TitreSansPrefixe(Fichier f, string t)
        {
            if (string.IsNullOrWhiteSpace(t)) return t;
            var s = t.Trim();
            var cles = new[] { f.TagArtiste, f.TagArtisteAlbum, f.TagAlbum, f.Groupe?.ArtisteFinal, f.Groupe?.AlbumFinal }
                .Select(x => Noms.Cle(x ?? "")).Where(x => x.Length >= 3).Distinct().ToList();
            for (int k = 0; k < 3; k++)
            {
                for (int n = 0; n < 3; n++) { var r = RxNumTitre.Replace(s, ""); if (r == s || r.Length == 0) break; s = r; }
                int i = s.IndexOf(" - ", StringComparison.Ordinal);
                if (i <= 0 || i + 3 >= s.Length) break;
                // la tête est l'artiste ou l'album, éventuellement suivi d'autres mots (« Pathologic 2 OST ») : comparaison mot à mot
                var mots = s.Substring(0, i).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                bool ok = false;
                for (int m = 1; m <= mots.Length && !ok; m++) { var c0 = Noms.Cle(string.Join(" ", mots.Take(m))); ok = c0.Length >= 3 && cles.Contains(c0); }
                if (!ok) break;
                s = s.Substring(i + 3).Trim();
            }
            return s.Length > 0 ? s : t;
        }
        /// <summary>Clé d'un titre ou d'un nom de fichier sans le(s) numéro(s) de piste devant (« 01 - 01 Adrenaline Horror » = « Adrenaline Horror »).</summary>
        public static string CleSansNumero(string t)
        {
            if (t == null) return "";
            var s = t;
            for (int k = 0; k < 3; k++) { var r = RxNumTitre.Replace(s, ""); if (r == s || r.Length == 0) break; s = r; }
            return Noms.Cle(s.Length > 0 ? s : t);
        }

        public void DetecterFusionsDouteuses()
        {
            var cibles = Groupes.Where(g => !g.NePasToucher && Noms.Cle(g.Choix.Album) != Noms.Cle(Reglages.NomSansAlbum))
                .GroupBy(g => Noms.CleArtiste(g.Choix.Artiste) + "|" + Noms.Cle(g.Choix.Album)).ToList();
            foreach (var cg in cibles)
            {
                var parDossier = cg.GroupBy(g => g.Dossier.RelAlbum, StringComparer.OrdinalIgnoreCase).ToList();
                if (parDossier.Count < 2) continue;
                var pistes = cg.SelectMany(g => g.Pistes).Where(f => f.Piste > 0).ToList();
                int Num(Fichier f) => (f.Disque <= 1 ? 1 : f.Disque) * 1000 + f.Piste;
                // dossiers comparés deux à deux : « autre album » quand la plupart de leurs numéros de piste communs ont des titres différents ;
                // sinon c'est le même album (morceaux complémentaires ou quelques titres écrits autrement) et ils restent ensemble
                int nd = parDossier.Count;
                var parNum = parDossier.Select(x => x.SelectMany(g => g.Pistes).Where(f => f.Piste > 0).GroupBy(Num)
                    .ToDictionary(k => k.Key, k => new HashSet<string>(k.Select(CleTitre)))).ToList();
                // même morceau dans le même format (numéro + titre + extension) : deux exemplaires du même album, jamais dans un même dossier
                var exemplaires = parDossier.Select(x => new HashSet<string>(x.SelectMany(g => g.Pistes).Where(f => f.Piste > 0)
                    .Select(f => Num(f) + "|" + CleTitre(f) + "|" + f.Ext.ToLowerInvariant()))).ToList();
                var lien = Enumerable.Range(0, nd).ToArray();
                int Racine(int i) { while (lien[i] != i) i = lien[i] = lien[lien[i]]; return i; }
                var differents = new List<(int, int)>();
                int conflits = 0;
                for (int i = 0; i < nd; i++)
                    for (int k2 = i + 1; k2 < nd; k2++)
                    {
                        var com = parNum[i].Keys.Where(parNum[k2].ContainsKey).ToList();
                        if (com.Count == 0) continue;
                        int conf = com.Count(n => !parNum[i][n].Overlaps(parNum[k2][n]));
                        if (conf > 0 && conf * 2 >= com.Count) { differents.Add((i, k2)); conflits = Math.Max(conflits, conf); }
                        else if (exemplaires[i].Overlaps(exemplaires[k2])) differents.Add((i, k2));
                        else lien[Racine(i)] = Racine(k2);
                    }
                int doublons = pistes.GroupBy(f => Num(f) + "|" + CleTitre(f) + "|" + f.Ext.ToLowerInvariant())
                    .Count(x => x.Select(f => f.Groupe.Dossier.RelAlbum.ToLowerInvariant()).Distinct().Count() > 1);
                if (conflits == 0 && doublons == 0) continue;

                var nomCible = cg.First().Choix.Album;
                // celui qui est déjà au bon endroit garde le nom ; sinon le plus gros
                bool petit(IGrouping<string, Groupe> x) => x.Key.Length == 0 || x.Sum(g => g.Pistes.Count) <= 2;
                if (parDossier.Count(x => !petit(x)) < 2) continue; // quelques fichiers isolés : ils rejoignent l'album
                var garde = parDossier.FirstOrDefault(x => !petit(x) && DejaAuBonEndroit(x.First()))
                            ?? parDossier.Where(x => !petit(x)).OrderByDescending(x => x.Sum(g => g.Pistes.Count)).First();
                bool nomAcceptable(string n) => n != null && (Noms.Cle(n).Contains(Noms.Cle(nomCible)) || (conflits > 0 && Noms.Cle(n).Length >= 6));
                var pris = new HashSet<string> { Noms.Cle(nomCible) };
                var tous = parDossier.Select(x => x.Key.Length == 0 ? "(racine)" : x.Key).ToList();
                string pourquoi = conflits > 0
                    ? $"Même nom d'album que {{0}} mais morceaux différents ({conflits} numéros de piste avec des titres différents)"
                    : $"Autre exemplaire du même album que {{0}} ({doublons} morceaux en double)";
                int copie = 2;
                // même album que celui qui garde le nom : dans son groupe, ou jamais « différent » d'aucun dossier de son groupe
                int iGarde = parDossier.IndexOf(garde);
                bool memeAlbumQueGarde(IGrouping<string, Groupe> x)
                {
                    int i = parDossier.IndexOf(x);
                    if (Racine(i) == Racine(iGarde)) return true;
                    var grp = Enumerable.Range(0, nd).Where(j => Racine(j) == Racine(i)).ToList();
                    return !differents.Any(d => (grp.Contains(d.Item1) && Racine(d.Item2) == Racine(iGarde)) || (grp.Contains(d.Item2) && Racine(d.Item1) == Racine(iGarde)));
                }
                var nomDuGroupe = new Dictionary<int, string>();
                void Separer(IGrouping<string, Groupe> x, string nom)
                {
                    foreach (var g in x)
                    {
                        if (g.Choix.Origine == "Personnalisé") continue;
                        var c = new Candidat { Origine = "Gardé séparé", Artiste = g.Choix.Artiste, Album = nom };
                        g.Candidats.Insert(0, c); g.Choix = c;
                        g.Remarques.Add("Gardé séparé par défaut (choisis « Tags » pour réunir)");
                    }
                }
                foreach (var x in parDossier)
                {
                    var autres = string.Join(" | ", tous.Where(t => !t.Equals(x.Key.Length == 0 ? "(racine)" : x.Key, StringComparison.OrdinalIgnoreCase)).Take(3));
                    foreach (var g in x)
                    {
                        g.Remarques.Add(string.Format(pourquoi, autres));
                        g.Statut = Statut.AVerifier;
                    }
                    if (x == garde || (conflits > 0 && memeAlbumQueGarde(x))) { foreach (var g in x) g.Remarques.Add("Garde le nom « " + nomCible + " »"); continue; }
                    if (conflits > 0 && nomDuGroupe.TryGetValue(Racine(parDossier.IndexOf(x)), out var nomPris)) { Separer(x, nomPris); continue; }
                    if (petit(x)) { foreach (var g in x) g.Remarques.Add("Fichiers isolés : rejoignent « " + nomCible + " » (copie identique ou nom déjà pris : laissé en place)"); continue; }
                    // nom distinct : nom réel du dossier, sinon « (copie n) »
                    var essais = new List<string>();
                    var d0 = x.First().Dossier;
                    if (d0.AlbumBrut != null) essais.Add(d0.AlbumBrut);
                    var dernier = d0.RelAlbum.Split(Noms.SepC).Last();
                    if (dernier.Length > 0) essais.Add(dernier);
                    string nom = essais.FirstOrDefault(e => nomAcceptable(e) && !pris.Contains(Noms.Cle(e)));
                    while (nom == null) { var c2 = $"{nomCible} (copie {copie++})"; if (!pris.Contains(Noms.Cle(c2))) nom = c2; }
                    pris.Add(Noms.Cle(nom));
                    if (conflits > 0) nomDuGroupe[Racine(parDossier.IndexOf(x))] = nom;
                    Separer(x, nom);
                }
            }
        }
    }

    /// <summary>Qualité audio d'un fichier, pour garder la meilleure de deux versions du même morceau.</summary>
    public static class Qualite
    {
        static readonly string[] ExtSansPerte = { ".flac", ".wav", ".aif", ".aiff", ".aifc", ".ape", ".wv", ".tta", ".ofr", ".dsf", ".dff" };
        public static bool EstDsd(string ext) => ext == ".dsf" || ext == ".dff";
        public class Info { public bool SansPerte; public int Bits; public int Debit; public double Duree; public string Codec; public int Frequence; public bool Pro;
            public override string ToString() => $"{Codec}{(SansPerte ? " sans perte" : "")}{(Bits > 0 && SansPerte ? $" {Bits} bits" : "")}, {Debit} kb/s"; }
        public static Info Lire(string chemin)
        {
            using (var t = TagLib.File.Create(new LectureSeule(chemin), TagLib.ReadStyle.Average))
            {
                var p = t.Properties;
                if (p == null) return null;
                var desc = string.Join(" ", p.Codecs.Where(c => c != null && (c.MediaTypes & TagLib.MediaTypes.Audio) != 0).Select(c => c.Description ?? ""));
                var ext = Path.GetExtension(chemin).ToLowerInvariant();
                bool sansPerte = ExtSansPerte.Contains(ext) || desc.IndexOf("alac", StringComparison.OrdinalIgnoreCase) >= 0 || desc.IndexOf("lossless", StringComparison.OrdinalIgnoreCase) >= 0;
                var codec = desc.IndexOf("alac", StringComparison.OrdinalIgnoreCase) >= 0 ? "ALAC" : desc.IndexOf("mp4a", StringComparison.OrdinalIgnoreCase) >= 0 ? "AAC" : ext.TrimStart('.').ToUpperInvariant();
                var debit = p.AudioBitrate;
                // débit non fourni (ALAC, APE…) ou impossible (AAC brut lu sans en-tête de durée) : taille du fichier / durée
                if ((debit <= 0 || (!sansPerte && debit > 1500)) && p.Duration.TotalSeconds > 0) debit = (int)(new FileInfo(chemin).Length * 8 / p.Duration.TotalSeconds / 1000);
                if (codec == "WMA" && sansPerte) codec = "WMA Lossless";
                var bits = p.BitsPerSample;
                if (codec == "ALAC" && bits <= 0) bits = BitsAlac(chemin);
                return new Info { SansPerte = sansPerte, Bits = bits, Debit = debit, Duree = p.Duration.TotalSeconds, Codec = codec, Frequence = p.AudioSampleRate,
                    Pro = desc.IndexOf(" pro", StringComparison.OrdinalIgnoreCase) >= 0 || desc.IndexOf("voice", StringComparison.OrdinalIgnoreCase) >= 0 };
            }
        }
        /// <summary>Profondeur (16, 24…) d'un fichier ALAC : lue dans la configuration ALAC de la boîte « moov » (TagLib ne la donne pas).</summary>
        public static int BitsAlac(string chemin)
        {
            try
            {
                using (var fs = new FileStream(chemin, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var h = new byte[16]; long pos = 0;
                    while (pos + 8 <= fs.Length)
                    {
                        fs.Position = pos; if (fs.Read(h, 0, 8) < 8) break;
                        long taille = ((long)h[0] << 24) | ((long)h[1] << 16) | ((long)h[2] << 8) | h[3];
                        var type = System.Text.Encoding.ASCII.GetString(h, 4, 4); int ent = 8;
                        if (taille == 1) { if (fs.Read(h, 8, 8) < 8) break; taille = 0; for (int i = 8; i < 16; i++) taille = (taille << 8) | h[i]; ent = 16; }
                        else if (taille == 0) taille = fs.Length - pos;
                        if (taille < ent) break;
                        if (type == "moov" && taille < 64L * 1024 * 1024)
                        {
                            var b = new byte[taille - ent]; fs.Position = pos + ent; int lu = 0; while (lu < b.Length) { int r = fs.Read(b, lu, b.Length - lu); if (r <= 0) break; lu += r; }
                            int dernier = -1;
                            for (int i = 0; i + 4 <= lu; i++) if (b[i] == 'a' && b[i + 1] == 'l' && b[i + 2] == 'a' && b[i + 3] == 'c') dernier = i;
                            // boîte de configuration : 'alac' + version/drapeaux (4) + frameLength (4) + compatibleVersion (1) + bitDepth (1)
                            if (dernier >= 0 && dernier + 13 < lu) { int bd = b[dernier + 13]; if (bd == 16 || bd == 20 || bd == 24 || bd == 32) return bd; }
                            return 0;
                        }
                        pos += taille;
                    }
                }
            }
            catch { }
            return 0;
        }
        /// <summary>Vrai si « nouveau » est le même morceau (même durée à 2 s près) et nettement meilleur que « ancien » :
        /// sans perte contre compressé, puis plus de bits, puis débit supérieur d'au moins 10 %.</summary>
        public static bool Meilleur(string nouveau, string ancien, out string qn, out string qa)
        {
            qn = qa = null;
            try
            {
                var n = Lire(nouveau); var a = Lire(ancien);
                if (n == null || a == null || n.Duree <= 0 || a.Duree <= 0 || Math.Abs(n.Duree - a.Duree) > 2) return false;
                qn = n.ToString(); qa = a.ToString();
                if (n.SansPerte != a.SansPerte) return n.SansPerte;
                if (n.SansPerte && n.Bits != a.Bits && n.Bits > 0 && a.Bits > 0) return n.Bits > a.Bits;
                return n.Debit > a.Debit * 1.1;
            }
            catch { return false; }
        }
    }

    /// <summary>Accès TagLib strictement en lecture (aucune écriture possible).</summary>
    class LectureSeule : TagLib.File.IFileAbstraction
    {
        readonly string chemin;
        public LectureSeule(string c) { chemin = c; }
        public string Name => chemin;
        public Stream ReadStream => new FileStream(chemin, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536);
        public Stream WriteStream => throw new InvalidOperationException("Écriture interdite");
        public void CloseStream(Stream stream) => stream?.Dispose();
    }
}
