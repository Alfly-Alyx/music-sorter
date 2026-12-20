using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;

namespace RangeurMusique
{
    /// <summary>Calcule toutes les opérations sans rien toucher sur le disque (lecture seule).</summary>
    public class Simulation
    {
        readonly Analyse an;
        readonly string dest;
        readonly Reglages reg;
        readonly Dictionary<string, string> hashCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public Simulation(Analyse a, string destination)
        {
            an = a; reg = a.Reglages;
            dest = string.IsNullOrWhiteSpace(destination) ? a.Racine : Path.GetFullPath(destination).TrimEnd('\\', '/');
        }

        public Plan Calculer(IProgress<string> progres, CancellationToken stop)
        {
            var plan = new Plan { Racine = an.Racine, Destination = dest, NbFichiersTotal = an.Fichiers.Count };
            Harmoniser();

            // ---- 1. Dossier cible de chaque morceau ----
            var cibleDossier = new Dictionary<Fichier, string>();
            var baseAlbum = new Dictionary<Fichier, string>();
            var parAlbum = an.Groupes.Where(g => !g.NePasToucher).SelectMany(g => g.Pistes)
                .GroupBy(f => Noms.CleArtiste(f.Groupe.ArtisteFinal) + "|" + Noms.Cle(f.Groupe.AlbumFinal));
            foreach (var alb in parAlbum)
            {
                var pistes = alb.ToList();
                var disques = pistes.Where(f => f.Disque > 0).Select(f => f.Disque).Distinct().Count();
                var formats = pistes.Select(f => f.Ext.ToLowerInvariant()).Distinct().Count();
                // Même album en plusieurs formats venant de dossiers séparés (FLAC, WAV…) : un sous-dossier par format
                bool sansAlbum = Noms.Cle(pistes[0].Groupe.AlbumFinal) == Noms.Cle(reg.NomSansAlbum);
                // Le même morceau existe en plusieurs formats (FLAC + MP3 + WAV…) : un dossier par type de fichier
                // Plusieurs exemplaires du même album dans des formats différents : un dossier d'album par format.
                // Il faut au moins deux formats qui ont chacun ≥ 3 morceaux, dont la moitié existe aussi dans un autre format
                // (un morceau isolé en double ne crée pas de dossier à part). Jamais pour les morceaux sans album.
                bool sousFormats = false;
                if (!sansAlbum && formats > 1)
                {
                    // sans les numéros de piste devant : le nom « 01 - 01 Adrenaline Horror » (renommé d'après un titre « 01 Adrenaline Horror ») = « 01 - Adrenaline Horror »
                    // et sans l'artiste écrit devant (« Theodor Bastard - Darkness » = « Darkness »)
                    string sansArtiste(Fichier f, string k)
                    {
                        foreach (var a in new[] { f.TagArtiste, f.TagArtisteAlbum, f.Groupe.ArtisteFinal })
                        {
                            var ka = Noms.Cle(a ?? "");
                            if (ka.Length >= 3 && k.Length > ka.Length + 2 && k.StartsWith(ka)) return k.Substring(ka.Length);
                        }
                        return k;
                    }
                    string cleTitre(Fichier f) => sansArtiste(f, Analyse.CleSansNumero(Analyse.TitreSansPrefixe(f, f.Titre ?? "")));
                    string cleNom(Fichier f) => sansArtiste(f, Analyse.CleSansNumero(Analyse.TitreSansPrefixe(f, Path.GetFileNameWithoutExtension(f.Nom))));
                    var parFormat = pistes.GroupBy(f => NomFormat(f)).ToList();
                    bool aJumeau(Fichier f) => pistes.Any(o => NomFormat(o) != NomFormat(f) &&
                        ((cleTitre(f).Length > 0 && cleTitre(o) == cleTitre(f)) || cleNom(o) == cleNom(f)));
                    int complets = parFormat.Count(x => x.Count() >= 3 && x.Count(aJumeau) * 2 >= x.Count());
                    sousFormats = complets >= 2;
                    // déjà rangés en « Album [FLAC] » / « Album [MP3] » par un passage précédent : on garde cette séparation
                    if (!sousFormats && parFormat.Count(x => x.Any(f => Path.GetFileName(f.DossierRel).EndsWith("[" + NomFormat(f) + "]", StringComparison.OrdinalIgnoreCase))) >= 2)
                        sousFormats = true;
                }
                foreach (var f in pistes)
                {
                    // plusieurs formats : un dossier d'album par format, « Album [FLAC] », « Album [MP3] »
                    var nomAlbum = sousFormats ? f.Groupe.AlbumFinal + " [" + NomFormat(f) + "]" : f.Groupe.AlbumFinal;
                    var b = Path.Combine(dest, Noms.NomSur(f.Groupe.ArtisteFinal), Noms.NomSur(nomAlbum));
                    var c = b;
                    if (reg.SousDossiersDisques && !sansAlbum && disques > 1 && f.Disque > 0) c = Path.Combine(c, "CD" + f.Disque);
                    baseAlbum[f] = b; cibleDossier[f] = c;
                }
            }

            // ---- 2. Dossier cible des fichiers annexes (pochettes, .cue, .log…) ----
            var cartes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var audioParDossier = an.Fichiers.Where(f => f.EstAudio).ToLookup(f => f.DossierRel, StringComparer.OrdinalIgnoreCase);
            var tousDossiers = an.Fichiers.Select(f => f.DossierRel).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            string Carte(string rel)
            {
                if (cartes.TryGetValue(rel, out var r)) return r;
                r = null;
                if (rel.Length > 0)
                {
                    var direct = audioParDossier[rel].ToList();
                    if (direct.Count > 0)
                    {
                        if (direct.All(f => cibleDossier.ContainsKey(f)))
                        {
                            var ds = direct.Select(f => cibleDossier[f]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                            if (ds.Count == 1) r = ds[0];
                            else
                            {
                                var bs = direct.Select(f => baseAlbum[f]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                                if (bs.Count == 1) r = bs[0];
                                else
                                {
                                    // même album, formats mélangés dans le dossier : les annexes vont avec le format majoritaire
                                    var albums = direct.Select(f => Noms.CleArtiste(f.Groupe.ArtisteFinal) + "|" + Noms.Cle(f.Groupe.AlbumFinal)).Distinct().Count();
                                    if (albums == 1) r = direct.GroupBy(f => baseAlbum[f], StringComparer.OrdinalIgnoreCase).OrderByDescending(x => x.Count()).First().Key;
                                }
                            }
                        }
                    }
                    else
                    {
                        var pref = rel + Noms.Sep;
                        var desc = an.Fichiers.Where(f => f.EstAudio && f.DossierRel.StartsWith(pref, StringComparison.OrdinalIgnoreCase)).ToList();
                        if (desc.Count > 0)
                        {
                            if (desc.All(f => baseAlbum.ContainsKey(f)))
                            {
                                var bs = desc.Select(f => baseAlbum[f]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                                if (bs.Count == 1) r = bs[0];
                            }
                        }
                        else
                        {
                            int i = rel.LastIndexOf(Noms.SepC);
                            var parent = i < 0 ? "" : rel.Substring(0, i);
                            // dossier d'annexes rangé directement sous un dossier d'artiste (plusieurs albums possibles) : laissé en place
                            // (un dossier d'album dont la musique est dans CD1, FLAC… n'est pas concerné)
                            bool parentArtiste = parent.Length > 0 && !audioParDossier[parent].Any()
                                && an.Fichiers.Where(f => f.EstAudio && f.DossierRel.StartsWith(parent + Noms.Sep, StringComparison.OrdinalIgnoreCase))
                                    .Select(f => f.DossierRel.Substring(parent.Length + 1).Split(Noms.SepC)[0])
                                    .Any(n => !Noms.EstDossierDisque(n, out _) && !Noms.EstDossierFormat(n));
                            var p = parentArtiste ? null : Carte(parent);
                            if (p != null) r = Path.Combine(p, Noms.NomSur(rel.Substring(i + 1)));
                        }
                    }
                }
                cartes[rel] = r;
                return r;
            }

            // ---- 3. Opérations ----
            // fichiers créés automatiquement (pochettes en cache du Lecteur Windows Media, Thumbs.db, .DS_Store…) : mis de côté, jamais supprimés
            string MisDeCote(Fichier f) => Path.Combine(dest, Analyse.DossierInterne, "Mis de côté", f.Rel);
            var sansMorceau = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            var fichiersParDossier = an.Fichiers.ToLookup(x => x.DossierRel, StringComparer.OrdinalIgnoreCase);
            bool QueDesFichiersGeneres(string rel)
            {
                if (sansMorceau.TryGetValue(rel, out var v)) return v;
                // le dossier ne garde aucune musique : aucun morceau dessous, ou tous partent ailleurs
                var plein = Path.Combine(an.Racine, rel) + Noms.Sep;
                v = rel.Length > 0 && fichiersParDossier[rel].All(x => x.EstAudio || Noms.EstFichierGenere(x.Nom))
                    && an.Fichiers.Where(x => x.EstAudio && (x.DossierRel.Equals(rel, StringComparison.OrdinalIgnoreCase) || x.DossierRel.StartsWith(rel + Noms.Sep, StringComparison.OrdinalIgnoreCase)))
                        .All(x => cibleDossier.TryGetValue(x, out var cd2) && !(cd2 + Noms.Sep).StartsWith(plein, StringComparison.OrdinalIgnoreCase));
                sansMorceau[rel] = v; return v;
            }
            int id = 0;
            var aTraiter = new List<Operation>();
            foreach (var f in an.Fichiers.OrderBy(x => x.Rel, StringComparer.OrdinalIgnoreCase))
            {
                stop.ThrowIfCancellationRequested();
                var op = new Operation { Id = ++id, Fichier = f, Source = f.Chemin, Taille = f.Taille, Modif = f.Modif };
                string dossierCible = f.EstAudio ? (cibleDossier.TryGetValue(f, out var cd) ? cd : null) : Carte(f.DossierRel);
                if (dossierCible == null && !f.EstAudio && QueDesFichiersGeneres(f.DossierRel))
                {
                    op.Type = TypeOp.Deplacer; op.MisDeCote = true; op.Cible = MisDeCote(f);
                    op.Raison = "Dossier sans musique qui ne contient que des pochettes en cache / fichiers système : mis de côté dans " + Analyse.DossierInterne + "\\Mis de côté (rien n'est supprimé)";
                    plan.Ops.Add(op); aTraiter.Add(op); continue;
                }
                // album laissé en place (« Ne pas toucher », infos manquantes…) : seul « 00 - » est retiré, sur place, si l'option est cochée
                if (dossierCible == null && f.EstAudio && reg.RetirerZeros)
                {
                    var sansZeros = Noms.SansZeros(f.Nom);
                    if (!string.Equals(sansZeros, f.Nom, StringComparison.Ordinal))
                    {
                        op.Cible = Path.Combine(Path.GetDirectoryName(f.Chemin), sansZeros);
                        op.Type = TypeOp.Deplacer;
                        op.Raison = "Album laissé en place : « 00 - » retiré du nom, le fichier reste dans son dossier";
                        plan.Ops.Add(op); aTraiter.Add(op); continue;
                    }
                }
                if (dossierCible == null)
                {
                    op.Type = TypeOp.Ignore;
                    op.Raison = f.EstAudio ? "Album laissé en place"
                        : f.DossierRel.Length == 0 ? "Fichier annexe à la racine : laissé en place"
                        : !an.Fichiers.Any(x => x.EstAudio && (x.DossierRel.Equals(f.DossierRel, StringComparison.OrdinalIgnoreCase) || x.DossierRel.StartsWith(f.DossierRel + Noms.Sep, StringComparison.OrdinalIgnoreCase)))
                            ? "Dossier sans aucun morceau (reste d'un ancien rangement ?) : laissé en place"
                        : "Dossier qui contient plusieurs albums, ou un album laissé en place : annexe laissée en place";
                    plan.Ops.Add(op); continue;
                }
                // le nom du fichier ne change jamais, sauf si l'option « 01 - Titre » est cochée
                var nomFichier = f.EstAudio && reg.RenommerFichiers ? NouveauNom(f) : f.EstAudio && reg.RetirerZeros ? Noms.SansZeros(f.Nom) : f.Nom;
                op.Cible = Path.Combine(dossierCible, nomFichier);
                op.Type = string.Equals(op.Cible, op.Source, StringComparison.OrdinalIgnoreCase) ? TypeOp.DejaEnPlace : TypeOp.Deplacer;
                plan.Ops.Add(op);
                if (op.Type == TypeOp.Deplacer) aTraiter.Add(op);
            }

            // ---- 3b. Doublons de moindre qualité : envoyés dans le dossier des doublons (Bureau), jamais supprimés, annulables ----
            var decisions = new Dictionary<Operation, Doublons.Decision>();
            var copiesAutoradio = new Dictionary<Fichier, Fichier>();
            if (reg.Doublons && !string.IsNullOrWhiteSpace(reg.DossierDoublons))
            {
                progres?.Report("Recherche des doublons de moindre qualité…");
                var racDoublons = Path.GetFullPath(reg.DossierDoublons).TrimEnd('\\', '/');
                plan.DossierDoublons = racDoublons;
                var opDe = new Dictionary<Fichier, Operation>();
                foreach (var o in plan.Ops) if (o.Fichier != null) opDe[o.Fichier] = o;
                var envoyes = new HashSet<Fichier>();
                foreach (var dd in Doublons.Chercher(an.Fichiers, progres, x => opDe.TryGetValue(x, out var ox) && ox.Type == TypeOp.DejaEnPlace))
                {
                    if (!opDe.TryGetValue(dd.Fichier, out var o) || o.MisDeCote) continue;
                    if (o.Type != TypeOp.Deplacer && o.Type != TypeOp.DejaEnPlace) continue;      // album « ne pas toucher », laissé en place…
                    if (dd.Fichier.Groupe != null && dd.Fichier.Groupe.NePasToucher) continue;
                    if (!opDe.TryGetValue(dd.Garde, out var og) || og.MisDeCote) continue;          // la version gardée doit rester dans la bibliothèque
                    var cible = Path.Combine(racDoublons, dd.Fichier.Rel);
                    if (cible.Length > 259 || File.Exists(cible) || Directory.Exists(cible)) continue;
                    var gardeOu = og.Type == TypeOp.Deplacer ? og.Cible : og.Source;
                    var avant = o.Type;
                    o.AvantType = o.Type; o.AvantCible = o.Cible; o.AvantRaison = o.Raison;
                    decisions[o] = dd;
                    o.Type = TypeOp.Deplacer; o.MisDeCote = true; o.Doublon = true; o.Cible = cible;
                    o.Raison = $"Doublon de moindre qualité ({dd.Q}) : même morceau en {dd.QGarde} gardé dans « {(gardeOu.StartsWith(dest + Noms.Sep, StringComparison.OrdinalIgnoreCase) ? gardeOu.Substring(dest.Length + 1) : gardeOu)} »";
                    if (avant != TypeOp.Deplacer) aTraiter.Add(o);
                    envoyes.Add(dd.Fichier);
                }
                foreach (var kv in Doublons.Autoradio) copiesAutoradio[kv.Key] = kv.Value;
                // dossier dont toute la musique part dans les doublons : ses pochettes et annexes partent avec lui
                if (envoyes.Count > 0)
                {
                    var audioPar = an.Fichiers.Where(x => x.EstAudio).ToList();
                    foreach (var d in envoyes.Select(x => x.DossierRel).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
                    {
                        if (d.Length == 0) continue;
                        var pref = d + Noms.Sep;
                        bool tout = audioPar.Where(x => x.DossierRel.Equals(d, StringComparison.OrdinalIgnoreCase) || x.DossierRel.StartsWith(pref, StringComparison.OrdinalIgnoreCase)).All(envoyes.Contains);
                        if (!tout) continue;
                        foreach (var o in plan.Ops.Where(x => x.Fichier != null && !x.Fichier.EstAudio && !x.Doublon && (x.Fichier.DossierRel.Equals(d, StringComparison.OrdinalIgnoreCase) || x.Fichier.DossierRel.StartsWith(pref, StringComparison.OrdinalIgnoreCase))).ToList())
                        {
                            var cible = Path.Combine(racDoublons, o.Fichier.Rel);
                            if (cible.Length > 259 || File.Exists(cible)) continue;
                            var avant = o.Type;
                            o.Type = TypeOp.Deplacer; o.MisDeCote = true; o.Doublon = true; o.Cible = cible;
                            o.Raison = "Annexe d'un album envoyé dans les doublons : part avec lui";
                            if (avant != TypeOp.Deplacer) aTraiter.Add(o);
                        }
                    }
                }
            }

            // « 01 - Titre » qui donnerait le même nom à plusieurs fichiers (titres identiques dans les tags) : on garde leur nom actuel (sans les « 00 - »)
            if (reg.RenommerFichiers)
            {
                foreach (var grp in plan.Ops.Where(o => o.Cible != null && o.Fichier != null && o.Fichier.EstAudio && !o.MisDeCote).GroupBy(o => o.Cible, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).ToList())
                    foreach (var o in grp)
                    {
                        var nom = reg.RetirerZeros ? Noms.SansZeros(o.Fichier.Nom) : o.Fichier.Nom;
                        o.Cible = Path.Combine(Path.GetDirectoryName(o.Cible), nom);
                        var avant = o.Type;
                        o.Type = string.Equals(o.Cible, o.Source, StringComparison.OrdinalIgnoreCase) ? TypeOp.DejaEnPlace : TypeOp.Deplacer;
                        if (avant == TypeOp.Deplacer && o.Type != TypeOp.Deplacer) aTraiter.Remove(o);
                        else if (avant != TypeOp.Deplacer && o.Type == TypeOp.Deplacer) aTraiter.Add(o);
                    }
            }

            // ---- 4. Collisions : jamais d'écrasement ----
            progres?.Report("Recherche des doublons et collisions…");
            var occupe = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // cible -> fichier qui l'occupera
            foreach (var op in plan.Ops.Where(o => o.Type != TypeOp.Deplacer)) occupe[op.Source] = op.Source; // ce qui ne bouge pas reste
            var sourcesQuiPartent = new HashSet<string>(aTraiter.Select(o => o.Source), StringComparer.OrdinalIgnoreCase);
            // contenu par dossier d'arrivée (fichiers déjà présents + arrivants), pour repérer les copies identiques sous un autre nom
            var parDossierCible = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            List<string> Contenu(string dossier)
            {
                if (parDossierCible.TryGetValue(dossier, out var l)) return l;
                l = new List<string>();
                try { if (Directory.Exists(dossier)) l.AddRange(Directory.GetFiles(dossier).Where(x => !sourcesQuiPartent.Contains(x))); } catch { }
                parDossierCible[dossier] = l;
                return l;
            }
            bool MettreDeCote(Operation op, string pourquoi)
            {
                if (op.Fichier.EstAudio || !Noms.EstFichierGenere(op.Fichier.Nom)) return false;
                var mc = MisDeCote(op.Fichier);
                if (occupe.ContainsKey(mc) || File.Exists(mc) || Directory.Exists(mc) || mc.Length > 259) return false;
                op.Type = TypeOp.Deplacer; op.MisDeCote = true; op.Cible = mc;
                op.Raison = pourquoi + " : mis de côté dans " + Analyse.DossierInterne + "\\Mis de côté (rien n'est supprimé)";
                occupe[mc] = op.Source;
                return true;
            }
            foreach (var op in aTraiter.ToList())
            {
                stop.ThrowIfCancellationRequested();
                if (op.Type != TypeOp.Deplacer) continue; // remis en place entre-temps (copie autoradio remplaçante)
                if (op.MisDeCote) { occupe[op.Cible] = op.Source; continue; }
                var dcible = Path.GetDirectoryName(op.Cible);
                var jumeau = Contenu(dcible).FirstOrDefault(x => !string.Equals(x, op.Source, StringComparison.OrdinalIgnoreCase) && Identiques(op.Source, x));
                if (jumeau != null && MettreDeCote(op, "Pochette en cache / fichier système déjà présent à l'arrivée")) continue;
                if (jumeau != null)
                {
                    op.Type = TypeOp.DoublonIdentique;
                    op.Raison = "Copie identique (même contenu) de " + jumeau + " : laissé en place, rien n'est supprimé";
                    occupe[op.Source] = op.Source;
                    continue;
                }
                var cible = op.Cible;
                string autre = null;
                if (occupe.TryGetValue(cible, out var o2)) autre = o2;
                else if (File.Exists(cible) && !sourcesQuiPartent.Contains(cible)) autre = cible;
                else if (Directory.Exists(cible)) autre = cible;
                if (autre != null && !Directory.Exists(autre) && MettreDeCote(op, "Une autre pochette en cache / fichier système du même nom est déjà à l'arrivée")) continue;
                // même morceau, même nom, déjà en place mais de moins bonne qualité : l'ancien est mis de côté (jamais supprimé), le meilleur prend sa place
                if (autre != null && op.Fichier.EstAudio && File.Exists(autre) && !sourcesQuiPartent.Contains(autre))
                {
                    var ex = plan.Ops.FirstOrDefault(o => o.Type == TypeOp.DejaEnPlace && o.Fichier.EstAudio && string.Equals(o.Source, autre, StringComparison.OrdinalIgnoreCase));
                    var mc = ex == null ? null : plan.DossierDoublons != null ? Path.Combine(plan.DossierDoublons, ex.Fichier.Rel) : MisDeCote(ex.Fichier);
                    // la copie gardée pour l'autoradio n'est jamais écartée, sauf si une copie équivalente (même qualité, lisible par l'autoradio) peut la remplacer
                    Operation remplacante = null; Fichier gardeAuto = null;
                    if (ex != null && copiesAutoradio.TryGetValue(ex.Fichier, out gardeAuto))
                    {
                        Doublons.Qualites.TryGetValue(ex.Fichier, out var qEx);
                        remplacante = qEx == null ? null : decisions.Where(kv => kv.Key.Doublon && kv.Value.Garde == gardeAuto && kv.Key.AvantType == TypeOp.DejaEnPlace
                                && Doublons.LisibleAutoradio(kv.Key.Fichier, kv.Value.Q) && Doublons.Equivalent(kv.Value.Q, qEx)
                                && !plan.Ops.Any(x => x.Doublon && !x.Fichier.EstAudio && x.Fichier.DossierRel.Equals(kv.Key.Fichier.DossierRel, StringComparison.OrdinalIgnoreCase)))
                            .Select(kv => kv.Key).FirstOrDefault();
                        if (remplacante == null) ex = null; // pas de remplaçante : on garde la copie autoradio, le nouveau reste en place
                    }
                    if (ex != null && !(ex.Fichier.Groupe != null && ex.Fichier.Groupe.NePasToucher) && !occupe.ContainsKey(mc) && !File.Exists(mc) && mc.Length <= 259
                        && Qualite.Meilleur(op.Source, autre, out var qNouveau, out var qAncien))
                    {
                        if (remplacante != null)
                        {
                            // la copie équivalente reprend le rôle de copie pour l'autoradio : elle reste où elle est
                            remplacante.Type = remplacante.AvantType; remplacante.Cible = remplacante.AvantCible; remplacante.Doublon = false; remplacante.MisDeCote = false;
                            remplacante.Raison = $"Gardé pour l'autoradio (même qualité que « {Path.GetFileName(ex.Source)} », qui laisse sa place à la meilleure version)";
                            aTraiter.Remove(remplacante); sourcesQuiPartent.Remove(remplacante.Source); occupe[remplacante.Source] = remplacante.Source;
                            copiesAutoradio.Remove(ex.Fichier); copiesAutoradio[remplacante.Fichier] = gardeAuto;
                        }
                        ex.Type = TypeOp.Deplacer; ex.MisDeCote = true; ex.Cible = mc; ex.Doublon = plan.DossierDoublons != null;
                        ex.Raison = ex.Doublon ? $"Doublon de moindre qualité ({qAncien}) : même morceau en {qNouveau} qui prend sa place"
                            : $"Même morceau en meilleure qualité ({qNouveau}) que celui-ci ({qAncien}) : mis de côté dans {Analyse.DossierInterne}\\Mis de côté (rien n'est supprimé)";
                        op.Raison = $"Meilleure qualité ({qNouveau}) que le fichier du même nom déjà là ({qAncien}), qui est mis de côté";
                        // l'ancien part d'abord, puis le meilleur prend sa place
                        plan.Ops.Remove(ex); plan.Ops.Insert(plan.Ops.IndexOf(op), ex);
                        occupe[mc] = ex.Source; occupe[cible] = op.Source;
                        Contenu(dcible).Add(op.Source);
                        continue;
                    }
                }
                if (autre != null)
                {
                    occupe[op.Source] = op.Source;
                    if (File.Exists(autre) && Identiques(op.Source, autre))
                    { op.Type = TypeOp.DoublonIdentique; op.Raison = "Copie identique (même contenu) de " + autre + " : laissé en place, rien n'est supprimé"; }
                    else
                    { op.Type = TypeOp.Ignore; op.Raison = "Un fichier différent du même nom arrive ou existe déjà dans " + Path.GetDirectoryName(cible) + " : laissé en place (jamais de renommage ni d'écrasement)"; }
                    continue;
                }
                if (cible.Length > 259)
                {
                    op.Type = TypeOp.Ignore; op.Raison = $"Chemin cible trop long ({cible.Length} caractères) : laissé en place";
                    occupe[op.Source] = op.Source; continue;
                }
                occupe[cible] = op.Source;
                Contenu(dcible).Add(op.Source);
            }

            // ---- 5. Avertissements ----
            var fusions = an.Groupes.Where(g => !g.NePasToucher)
                .GroupBy(g => Noms.CleArtiste(g.ArtisteFinal) + "|" + Noms.Cle(g.AlbumFinal))
                .Where(x => x.Select(g => g.Dossier.RelAlbum.ToLowerInvariant()).Distinct().Count() > 1);
            foreach (var x in fusions)
                plan.Avertissements.Add($"Réunis dans « {x.First().ArtisteFinal}\\{x.First().AlbumFinal} » : " + string.Join(" + ", x.Select(g => g.DossierActuelAffiche).Distinct()));
            // ---- 6. Dossiers existants dont seule la casse change (Windows ne fait pas la différence : il faut les renommer) ----
            var voulus = plan.Ops.Where(o => (o.Type == TypeOp.Deplacer || o.Type == TypeOp.DejaEnPlace) && o.Cible != null && o.Fichier.EstAudio)
                .Select(o => Path.GetDirectoryName(o.Cible)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var faits = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var v in voulus.OrderBy(x => x.Length))
            {
                if (!v.StartsWith(dest + Noms.Sep, StringComparison.OrdinalIgnoreCase)) continue;
                var parties = v.Substring(dest.Length + 1).Split(Noms.SepC);
                var reel = dest;   // chemin tel qu'il existe sur le disque
                var voulu = dest;
                foreach (var p in parties)
                {
                    voulu = Path.Combine(voulu, p);
                    string trouve = null;
                    try { if (Directory.Exists(reel)) trouve = Directory.GetDirectories(reel).Select(Path.GetFileName).FirstOrDefault(n => string.Equals(n, p, StringComparison.OrdinalIgnoreCase)); } catch { }
                    if (trouve == null) break;
                    var reelEnfant = Path.Combine(reel, trouve);
                    bool exacte = Directory.GetDirectories(reel).Select(Path.GetFileName).Any(n => n == p);
                    bool majOnly = trouve != p && !exacte && Noms.Majuscules(trouve) == p; // seulement des minuscules passées en majuscules
                    if (majOnly && faits.Add(voulu)) plan.DossiersRenommes.Add((reelEnfant, Path.Combine(reel, p)));
                    reel = Path.Combine(reel, majOnly ? p : trouve);
                }
            }
            // ---- 6b. WAV : tags des deux zones réunis et réécrits, ou conversion en FLAC ----
            var opsWav = new Dictionary<Operation, OpWav>();
            if ((reg.ReparerWav || reg.ConvertirFlac) && !string.IsNullOrWhiteSpace(reg.DossierOriginauxWav))
            {
                plan.DossierOriginauxWav = Path.GetFullPath(reg.DossierOriginauxWav).TrimEnd('\\', '/');
                var occupes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var o in plan.Ops) { var p = o.Type == TypeOp.Deplacer ? o.Cible : o.Source; if (p != null) occupes.Add(p); }
                // albums qui existent déjà en FLAC : leurs WAV ne sont pas convertis (sinon deux fois le même album en FLAC)
                string CleAlbum(Groupe g) => Noms.Cle(g.ArtisteFinal ?? "") + "|" + Noms.Cle(g.AlbumFinal ?? "");
                var albumsFlac = new HashSet<string>(plan.Ops.Where(o => o.Fichier != null && o.Fichier.EstAudio && o.Fichier.Ext == ".flac" && o.Fichier.Groupe != null && !o.Doublon && !o.MisDeCote
                    && (o.Type == TypeOp.Deplacer || o.Type == TypeOp.DejaEnPlace)).Select(o => CleAlbum(o.Fichier.Groupe)));
                int dejaFlac = 0;
                foreach (var op in plan.Ops)
                {
                    var f = op.Fichier; var g = f?.Groupe;
                    if (f == null || !f.EstAudio || f.Ext != ".wav" || op.MisDeCote || op.Doublon || g == null || g.NePasToucher) continue;
                    if (op.Type != TypeOp.Deplacer && op.Type != TypeOp.DejaEnPlace) continue;
                    bool flac = reg.ConvertirFlac && f.WavPcm;
                    if (flac && albumsFlac.Contains(CleAlbum(g))) { flac = false; dejaFlac++; }
                    if (!flac && (!reg.ReparerWav || f.WavAReparer == null)) continue;
                    var place = op.Type == TypeOp.Deplacer ? op.Cible : op.Source;
                    var final = flac ? Path.ChangeExtension(place, ".flac") : place;
                    if (flac && (occupes.Contains(final) || File.Exists(final)))
                    { plan.Avertissements.Add("Non converti en FLAC (un fichier porte déjà ce nom) : " + final); continue; }
                    var baseRel = place.StartsWith(plan.Destination + Noms.Sep, StringComparison.OrdinalIgnoreCase) ? plan.Destination : an.Racine;
                    var relDest = place.Substring(baseRel.Length).TrimStart('\\', '/');
                    var w = new OpWav
                    {
                        Op = op, Flac = flac, Final = final,
                        Raison = flac ? "converti en FLAC" + (f.WavAReparer != null ? " ; tags : " + f.WavAReparer : "") : f.WavAReparer,
                        Original = Path.Combine(plan.DossierOriginauxWav, f.Rel),
                        Temp = Path.Combine(plan.Destination, Analyse.DossierInterne, flac ? "FLAC" : "WAV réparés", flac ? Path.ChangeExtension(relDest, ".flac") : relDest),
                        Repli = new Wav.Valeurs
                        {
                            Titre = f.Titre, Piste = f.Piste,
                            Artiste = g.EstCompilation ? null : g.ArtisteFinal,
                            ArtisteAlbum = g.EstCompilation ? reg.NomCompilations : g.ArtisteFinal,
                            Album = g.AlbumInconnu || Noms.Cle(g.AlbumFinal ?? "") == Noms.Cle(reg.NomSansAlbum) ? null : g.AlbumFinal,
                        },
                        Imposees = new Wav.Valeurs(),
                    };
                    if (flac) occupes.Add(final);
                    plan.Wav.Add(w); opsWav[op] = w;
                }
                if (dejaFlac > 0) plan.Avertissements.Add($"{dejaFlac} WAV non convertis en FLAC : le même album existe déjà en FLAC dans la bibliothèque (leurs tags sont seulement réparés si besoin).");
            }
            // ---- 6c. Fichiers à la structure abîmée (tous formats) : réécrits au propre, son recopié tel quel et vérifié ----
            if (reg.ReparerStructure && !string.IsNullOrWhiteSpace(reg.DossierOriginauxStructure))
            {
                plan.DossierOriginauxStructure = Path.GetFullPath(reg.DossierOriginauxStructure).TrimEnd('\\', '/');
                foreach (var op in plan.Ops)
                {
                    var f = op.Fichier; var g = f?.Groupe;
                    if (f == null || f.StructProbleme == null || !f.StructReparable || op.MisDeCote || op.Doublon || opsWav.ContainsKey(op)) continue; // un WAV réécrit pour ses tags sort déjà propre
                    // réparé même dans un album « Ne pas toucher » : rien n'est déplacé ni renommé, le fichier reste à sa place
                    if (op.Type == TypeOp.DoublonIdentique) continue;
                    var place = op.Type == TypeOp.Deplacer ? op.Cible : op.Source;
                    var baseRel = place.StartsWith(plan.Destination + Noms.Sep, StringComparison.OrdinalIgnoreCase) ? plan.Destination : an.Racine;
                    var relDest = place.Substring(baseRel.Length).TrimStart('\\', '/');
                    plan.Wav.Add(new OpWav
                    {
                        Op = op, Structure = true, Final = place, Raison = f.StructProbleme,
                        Original = Path.Combine(plan.DossierOriginauxStructure, f.Rel),
                        Temp = Path.Combine(plan.Destination, Analyse.DossierInterne, "Fichiers réparés", relDest),
                    });
                }
            }
            // ---- 7. Tags artiste / artiste de l'album / album mis en accord avec le rangement ----
            //  - majuscules (mots tout en minuscules) ;
            //  - même artiste/album écrit autrement que l'orthographe retenue (« Police » → « The Police ») ;
            //  - morceaux rangés avec les copains du dossier : leur album prend celui des copains.
            foreach (var op in plan.Ops)
            {
                var f = op.Fichier;
                var g = f.Groupe;
                bool wav = opsWav.ContainsKey(op);
                if (!f.EstAudio || op.MisDeCote || f.ErreurTag != null || f.SonDouteux || (f.TagsRiffInfo && !wav) || f.TagsMkaBruts || (f.WavAReparer != null && !wav) || g == null) continue;
                void Ajouter(string champ, string[] avant, Func<string, string> voulu)
                {
                    if (avant == null || avant.Length == 0) return;
                    if (avant.Any(v => v != null && v.IndexOf(ModifTag.SepValeurs) >= 0)) return;
                    var apres = avant.Select(v => v == null ? v : voulu(v)).ToArray();
                    if (apres.SequenceEqual(avant, StringComparer.Ordinal)) return;
                    plan.Tags.Add(new ModifTag { Op = op, Champ = champ, Avant = avant, Apres = apres });
                }
                // « 00 - » devant le titre : même option que pour les noms de fichiers, albums laissés en place compris
                if (reg.RetirerZeros && f.TagTitreBrut != null && !f.TagTitreBrut.Any(char.IsControl))
                    Ajouter("TITRE", new[] { f.TagTitreBrut }, Noms.TitreSansZeros);
                if (g.NePasToucher || (op.Type == TypeOp.Ignore && op.Cible == null)) continue;
                string Artiste(string v)
                {
                    var art = g.ArtisteFinal;
                    if (art != null && !g.EstCompilation && g.Choix.Origine != "Personnalisé" && Noms.Cle(v) == Noms.Cle(art)) return art;
                    return Noms.Majuscules(v);
                }
                Ajouter("ARTISTE", f.TagPerformersBruts, Artiste);
                Ajouter("ARTISTE_ALBUM", f.TagAlbumArtistsBruts, Artiste);
                if (g.Choix.Origine == "Copains du dossier" && g.AlbumCopains != null)
                    Ajouter("ALBUM", new[] { f.TagAlbumBrut ?? "" }, v => g.AlbumCopains);
                else if (!string.IsNullOrWhiteSpace(f.TagAlbumBrut))
                    Ajouter("ALBUM", new[] { f.TagAlbumBrut }, v => Noms.Majuscules(v));
            }
            // les corrections de tags des WAV réécrits sont faites dans le nouveau fichier (pas par TagLib)
            foreach (var m in plan.Tags.Where(t => opsWav.ContainsKey(t.Op)).ToList())
            {
                var w = opsWav[m.Op]; var v = string.Join("/", m.Apres);
                if (m.Champ == "ARTISTE") w.Imposees.Artiste = v; else if (m.Champ == "ARTISTE_ALBUM") w.Imposees.ArtisteAlbum = v; else if (m.Champ == "ALBUM" && v.Length > 0) w.Imposees.Album = v; else if (m.Champ == "TITRE") w.Imposees.Titre = v;
                w.Raison += (w.Raison.Length > 0 ? " ; " : "") + $"{m.Champ.ToLowerInvariant().Replace('_', ' ')} « {m.AvantTexte} » → « {m.ApresTexte} »";
                plan.Tags.Remove(m);
            }
            // ---- 8. Dossiers déjà vides avant le rangement (restes d'un ancien rangement) ----
            if (reg.SupprimerDossiersVides)
            {
                try
                {
                    var pile = new Stack<string>(); pile.Push(an.Racine);
                    while (pile.Count > 0)
                    {
                        var d = pile.Pop();
                        string[] sous;
                        try { sous = Directory.GetDirectories(d); } catch { continue; }
                        foreach (var x in sous)
                        {
                            if (string.Equals(Path.GetFileName(x), Analyse.DossierInterne, StringComparison.OrdinalIgnoreCase)) continue;
                            if ((File.GetAttributes(x) & FileAttributes.ReparsePoint) != 0) continue; // liens / jonctions : pas touchés
                            bool vide; try { vide = !Directory.EnumerateFileSystemEntries(x).Any(); } catch { continue; }
                            if (vide) plan.DossiersVidesExistants.Add(x); else pile.Push(x);
                        }
                    }
                }
                catch { }
            }
            return plan;
        }

        /// <summary>Nom du dossier de format : d'après l'extension (FLAC, MP3, WAV, AIFF…) ; pour .m4a, ALAC/AAC si le dossier d'origine le précise.</summary>
        static string NomFormat(Fichier f)
        {
            var e = f.Ext.TrimStart('.').ToUpperInvariant();
            if (e == "AIF" || e == "AIFC") return "AIFF";
            if (e == "OGA") return "OGG";
            if (e == "DSF" || e == "DFF") return "DSD";
            if (e == "M4A" || e == "MP4")
            {
                var sf = f.Groupe.Dossier.SousFormat?.ToUpperInvariant() ?? "";
                if (sf.StartsWith("ALAC")) return "ALAC";
                if (sf.StartsWith("AAC")) return "AAC";
                return "M4A";
            }
            return e;
        }

        string NouveauNom(Fichier f)
        {
            var titre = reg.RetirerZeros ? Noms.TitreSansZeros(f.Titre) : f.Titre;
            if (string.IsNullOrWhiteSpace(titre)) return f.Nom;
            // titre qui commence déjà par son numéro de piste (« 01 Adrenaline Horror ») : pas de « 01 - 01 … »
            // pas de numéro de piste dans les tags mais un au début du titre (« 02 Maurice ») : c'est lui ; numéro répété (« 01 01 Live ») : retiré à chaque fois
            int piste = f.Piste;
            for (int k = 0; k < 3; k++)
            {
                var mn = System.Text.RegularExpressions.Regex.Match(titre, @"^0*(\d{1,3})\s*[-._)]?\s+(\S.*)$");
                if (!mn.Success || (piste != 0 && int.Parse(mn.Groups[1].Value) != piste)) break;
                piste = int.Parse(mn.Groups[1].Value); titre = mn.Groups[2].Value;
            }
            var n = "";
            if (piste > 0) n = piste.ToString("00") + " - ";
            if (f.Groupe.EstCompilation && !string.IsNullOrWhiteSpace(f.TagArtiste)) n += f.TagArtiste.Trim() + " - ";
            n += titre;
            return Noms.NomSur(n, 150) + f.Ext.ToLowerInvariant();
        }

        /// <summary>Même orthographe pour un même artiste / album dans toute la bibliothèque (« ASM » et « A.S.M » réunis).</summary>
        void Harmoniser()
        {
            var actifs = an.Groupes.Where(g => !g.NePasToucher).ToList();
            // orthographes avec « The » trouvées dans les tags de toute la bibliothèque (la plus fréquente par artiste)
            var orthographesThe = an.Fichiers.Where(f => f.EstAudio)
                .SelectMany(f => new[] { f.TagArtisteAlbum, Noms.SansFeat(f.TagArtiste) })
                .Where(x => x != null && x.Trim().StartsWith("The ", StringComparison.OrdinalIgnoreCase))
                .Select(x => x.Trim())
                .GroupBy(x => Noms.CleArtiste(x))
                .ToDictionary(x => x.Key, x => x.GroupBy(y => y, StringComparer.Ordinal).OrderByDescending(y => y.Count()).ThenBy(y => y.Key, StringComparer.Ordinal).First().Key);
            foreach (var parArt in actifs.GroupBy(g => Noms.CleArtiste(g.Choix.Artiste)))
            {
                var perso = parArt.FirstOrDefault(g => g.Choix.Origine == "Personnalisé");
                var art = perso != null ? perso.Choix.Artiste.Trim()
                    : parArt.GroupBy(g => g.Choix.Artiste.Trim())
                        // « The Bangles » plutôt que « Bangles » : la forme avec « The » l'emporte toujours, puis la plus fréquente
                        .OrderByDescending(x => x.Key.StartsWith("The ", StringComparison.OrdinalIgnoreCase))
                        .ThenByDescending(x => x.Sum(g => g.Pistes.Count)).ThenBy(x => x.Key, StringComparer.Ordinal).First().Key;
                // un seul tag (artiste ou artiste de l'album, n'importe où dans la bibliothèque) écrit « The Kooks » suffit : « The » n'est jamais retiré
                if (perso == null && !art.StartsWith("The ", StringComparison.OrdinalIgnoreCase)
                    && orthographesThe.TryGetValue(Noms.CleArtiste(art), out var avecThe)) art = avecThe;
                if (perso == null) art = Noms.Majuscules(Noms.RetirerFormat(art));
                var albums = new List<(List<Groupe> gs, string nom, bool perso)>();
                foreach (var parAlb in parArt.GroupBy(g => Noms.Cle(g.Choix.Album)))
                {
                    var p2 = parAlb.FirstOrDefault(g => g.Choix.Origine == "Personnalisé");
                    var alb = p2 != null ? p2.Choix.Album.Trim()
                        : parAlb.GroupBy(g => g.Choix.Album.Trim()).OrderByDescending(x => x.Sum(g => g.Pistes.Count)).ThenBy(x => x.Key, StringComparer.Ordinal).First().Key;
                    albums.Add((parAlb.ToList(), alb, p2 != null));
                }
                // jamais de format (FLAC, MP3…) dans un nom d'album, sauf s'il faut distinguer deux albums qui auraient sinon le même nom
                var cles = albums.Select(x => Noms.Cle(x.nom)).ToList();
                foreach (var x in albums)
                {
                    var nom = x.nom;
                    if (!x.perso)
                    {
                        var sans = Noms.RetirerFormat(nom);
                        if (Noms.Cle(sans) == Noms.Cle(nom) || !cles.Contains(Noms.Cle(sans))) nom = sans;
                        nom = Noms.Majuscules(nom);
                    }
                    foreach (var g in x.gs) { g.ArtisteFinal = art; g.AlbumFinal = nom; }
                }
            }
            foreach (var g in an.Groupes.Where(g => g.NePasToucher)) { g.ArtisteFinal = null; g.AlbumFinal = null; }
        }

        bool Identiques(string a, string b)
        {
            try
            {
                var fa = new FileInfo(a); var fb = new FileInfo(b);
                if (!fa.Exists || !fb.Exists || fa.Length != fb.Length) return false;
                return Empreinte(a) == Empreinte(b);
            }
            catch { return false; }
        }

        public string Empreinte(string chemin)
        {
            if (hashCache.TryGetValue(chemin, out var h)) return h;
            h = Hachage.Sha256(chemin);
            hashCache[chemin] = h;
            return h;
        }
    }

    public static class Hachage
    {
        public static string Sha256(string chemin)
        {
            using (var s = new FileStream(chemin, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20))
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(s)).Replace("-", "");
        }
    }
}
