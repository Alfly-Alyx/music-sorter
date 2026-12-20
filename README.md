# Music Sorter

[Français](#français) · [English](#english)

## Français

Range une bibliothèque musicale en `Artiste\Album\` d'après les tags, le nom des fichiers et le nom des dossiers actuels.
Un seul fichier : `MusicSorter.exe` (Windows 10/11, .NET Framework 4.8 déjà présent dans Windows). Pas besoin d'être administrateur.

### Utilisation
1. **Bibliothèque** : choisir le dossier (mémorisé pour la prochaine fois). **Ranger dans** : vide = range à l'intérieur de la bibliothèque.
2. **1. Analyser** (lecture seule) : chaque album reçoit un état.
   - *Déjà rangé* : rien ne bouge.
   - *À déplacer* : les tags et le dossier sont d'accord, seul l'emplacement change (fichiers en vrac, « Inconnu », nom de dossier avec [FLAC], année, « CD 1 »…).
   - *À vérifier* : désaccord entre tags et dossier, compilation douteuse, deux albums différents sous le même nom, ou plusieurs exemplaires du même album. Ces albums sont affichés en premier.
   - *Infos manquantes* : rien d'exploitable, laissé en place sauf si tu saisis artiste/album.
   - **Chercher les albums inconnus (Internet)** (bouton, jamais automatique) : pour les morceaux sans album, cherche l'album d'origine sur MusicBrainz (une recherche par seconde). Le résultat sert seulement au nom du dossier (album « À vérifier ») ; le tag album n'est pas rempli. Résultats gardés dans `%LOCALAPPDATA%\RangeurMusique\albums-trouves.tsv`.
   Pour chaque album, à droite : choisir « Tags », « Dossier actuel », « Ne pas toucher », ou saisir artiste/album soi-même. Choix en masse sur plusieurs lignes sélectionnées (Maj/Ctrl + clic, ou « Tout sélectionner » = toutes les lignes affichées par le filtre ; Ctrl+A marche aussi), par exemple « Ne pas toucher ». Double-clic = ouvre le dossier.
3. **2. Simuler** : liste de chaque fichier qui bougerait + arborescence finale + corrections de majuscules dans les tags (filtre « Majuscules corrigées dans les tags »). Rien n'est touché. « Exporter le rapport » donne tout en texte.
4. **3. Ranger pour de vrai** : seulement après une simulation à jour (tout changement de choix oblige à re-simuler).
5. **Annuler un rangement…** : choisir le journal (`_RangeurMusique\journal-….tsv` dans la bibliothèque, copie dans `%LOCALAPPDATA%\RangeurMusique\journaux`). L'annulation est simulée puis confirmée.

### Garanties
- Aucun fichier supprimé ou écrasé. Seuls des dossiers devenus vides sont supprimés (option), et recréés en cas d'annulation.
- Tags : seuls artiste, artiste de l'album, album et titre sont modifiés, pour être en accord avec le rangement : majuscules (« hooray for boobies » → « Hooray For Boobies »), orthographe retenue pour tout l'artiste (« Police » → « The Police » si c'est l'écriture la plus fréquente), album des copains du dossier ; et le titre, seulement pour retirer « 00 - » devant (option cochée par défaut, albums laissés en place compris). Fait au rangement réel, après les déplacements ; aucun autre tag n'est touché ; un tag changé entre-temps n'est pas modifié. Chaque correction est notée dans le journal (ancienne et nouvelle valeur) et l'annulation remet les anciennes valeurs.
- Noms de fichiers : « 00 - » devant le nom est retiré (option cochée par défaut), y compris dans les albums laissés en place, où le fichier est renommé dans son dossier ; « 01 - Titre » seulement si cette option est cochée (décochée par défaut). Nom déjà pris à l'arrivée par un fichier différent : le fichier reste à sa place (listé). Copie identique (même contenu SHA-256) : laissée en place et listée.
- Chaque déplacement est écrit dans le journal *avant* d'être fait. Même disque = simple renommage. Autre disque = copie, contrôle SHA-256, puis suppression de l'original seulement si la copie est identique.
- Un fichier modifié depuis la simulation n'est pas touché. Vérification à la fin : nombre de fichiers avant/après et taille de chaque fichier déplacé.

### Règles de rangement
- Artiste = « artiste de l'album » des tags, sinon l'artiste des morceaux (sans « feat. »). Plusieurs artistes sans artiste de l'album = « Various Artists » (à vérifier).
- Album = tag album, sans « CD 1 », « Disc 2 », « (3) » quand c'est le n° de disque. Albums en plusieurs disques : sous-dossiers `CD1`, `CD2` (option).
- Désaccord avec les tags : dès qu'une seule piste a un artiste ou un album dans ses tags qui ne dit pas comme son dossier actuel ou comme l'artiste écrit dans son nom de fichier (le titre et le numéro de piste ne comptent pas), ou que la proposition irait contre ses tags, tout l'album est sur « Ne pas toucher » par défaut (« À vérifier », avec le nombre de pistes concernées et la raison). Les propositions restent au choix.
  - Ne compte pas comme désaccord : un dossier qui précise l'album des tags sans le contredire (« [2000] JBT [EP] » pour l'album « JBT », « Live at St. Gallen (Live Album) » pour « Live at St. Gallen 7.3.05 ») ; un nom de fichier qui donne l'interprète quand l'artiste des tags n'est que le nom du jeu ou du film (« 01. RAKEL - … » avec artiste « Alan Wake », album « Alan Wake II OST »).
  - Reste un désaccord : l'album des tags n'est que le nom de l'artiste et le dossier dit plus (« Chopin » pour les 16 volumes de « Complete Piano Music ») ; ranger d'après les tags mélangerait ces albums.
- Copains du dossier (proposition, pas par défaut) : quelques pistes d'un dossier ont un autre album dans leurs tags alors qu'au moins 2/3 du dossier (3 morceaux minimum) disent le même : « Copains du dossier » les range avec la majorité et leur tag album prend celui des copains ; « Tags » les sépare.
- Même artiste/album écrit différemment (« ASM » / « A.S.M », « The Bangles » / « Bangles ») : une seule orthographe, la plus fréquente.
- Formats : jamais de type de fichier (FLAC, MP3, WAV…) dans un nom de dossier, sauf quand le même album existe en plusieurs formats : un dossier par format, `Artiste\Album [FLAC]`, `Artiste\Album [MP3]` (au moins 3 morceaux par format, dont la moitié en double). Un morceau isolé en double reste dans l'album unique. Les mentions « [FLAC] », « Mp3 320 kbps »… des anciens noms de dossiers sont retirées.
- Pochettes, .cue, .log, .nfo suivent leur album (dossier qui ne contient qu'un album). Fichiers sans album : `Artiste\Inconnu`.
- Majuscules : chaque mot écrit tout en minuscules prend une majuscule, dans les noms de dossiers d'artiste et d'album et dans les tags (« of », « de », « et » aussi). Les mots qui ont déjà une majuscule (AC/DC, iTunes, MCFLY) et « feat. », « ft. », « vs. » ne changent pas. Un dossier existant dont seule la casse change est renommé.
- Caractères interdits par Windows remplacés (`:` → ` -`, `?` et `*` retirés, etc.), chemins > 259 caractères laissés en place.

### Compiler
C# WinForms, .NET Framework 4.8. Avec le SDK .NET (6 ou plus, Windows ou Linux) : `dotnet build -c Release` → `bin/Release/net48/MusicSorter.exe`, un seul fichier (TagLib# et l'encodeur FLAC y sont intégrés comme ressources).

Mode ligne de commande pour les tests : `MusicSorter.exe --cli simuler|appliquer <dossier> <rapport> [--renommer] [--doublons <dossier>] [--wav <dossier originaux>] [--flac] [--structure <dossier originaux>]`, `--cli annuler <journal> <rapport>`, `--cli qualite <dossier> <sortie>`.

### Composants tiers
- [TagLib#](https://github.com/mono/taglib-sharp) 2.3.0 (`lib/TagLibSharp.dll`) : licence LGPL 2.1.
- [FLAC](https://xiph.org/flac/) 1.5.0, `flac.exe` et `libFLAC.dll` officiels Win32/Win64 (`lib/flac/`) : outils sous GPL, bibliothèque sous licence BSD Xiph ; textes dans `lib/flac/licences/`. Utilisés comme programme séparé, extrait dans `%LOCALAPPDATA%\RangeurMusique`.


### Historique des versions

#### Nouveau en 1.6.0
- Pochettes en cache et fichiers système (Folder.jpg, AlbumArtSmall.jpg, AlbumArt_{…}_Small/Large.jpg du Lecteur Windows Media, Thumbs.db, desktop.ini, .DS_Store) : quand le même nom existe déjà à l'arrivée, ou quand ils restent seuls dans un dossier sans musique, ils sont **mis de côté** dans `_RangeurMusique\Mis de côté\<chemin d'origine>` (jamais supprimés, l'annulation les remet). Les vieux dossiers vidés disparaissent.
- « Supprimer les dossiers devenus vides » supprime aussi les dossiers qui étaient déjà vides avant (journalisé, l'annulation les recrée).
- Un « artiste de l'album » qui n'est que le nom de l'album (ex. « Last Train Home (Original Soundtrack) ») est ignoré : les MP3 et les WAV du même album sont réunis (dossiers « [MP3] » / « [WAV] »).
- Renommage « 01 - Titre » : un titre qui commence déjà par son numéro ne donne plus « 01 - 01 Titre » (les noms déjà faits ainsi sont corrigés au prochain passage).
- Même album en plusieurs formats : reconnu même quand les noms de fichiers ont été renommés (« 01 - 01 … »), donc « [FLAC] » / « [MP3] » restent séparés au 2e passage.

#### Nouveau en 1.6.1
- Orthographe d'un artiste : la forme avec « The » l'emporte toujours (« The Bangles », « The Kooks », « The Gossip », « The Black Eyed Peas »), dès qu'un seul tag artiste ou artiste de l'album de la bibliothèque l'écrit ainsi. Les tags suivent.
- Compilations : toujours rangées dans « Various Artists » (pratique pour finir les tags).
- Pochettes en cache / .DS_Store d'un dossier dont toute la musique part : mises de côté dès le premier passage.
- Renommage « 01 - Titre » : un titre « 02 Maurice » sans numéro de piste dans les tags donne « 02 - Maurice ».

#### Nouveau en 1.6.2
- WMA dont une pochette intégrée est mal formée (ex. Stupeflip « The Hypnoflip Invasion ») : les tags sont maintenant écrits (en-tête WMA réécrit directement, pochettes recopiées telles quelles, son identique octet pour octet).
- Renommage « 01 - Titre » : un numéro répété au début du titre (« 01 01 Live ») est retiré à chaque fois → « 01 - Live ».

#### Nouveau en 1.6.3
- Même album en plusieurs formats : les titres sont comparés sans le numéro ni l'artiste écrit devant (« 01 Theodor Bastard - Darkness » = « Darkness »).
- Un album déjà rangé en « Album [MP3] » / « Album [WAV] » garde cette séparation aux passages suivants (avant, Theodor Bastard avait été refusionné).

#### Nouveau en 1.6.4 (moins de « Ne pas toucher »)
- Album des tags = juste le nom de l'artiste (« Chopin » pour les 17 volumes, « BallisticNG » pour « Extras ») : traité comme un album absent des tags, le nom du dossier est pris tel quel ; plus de désaccord. Le tag n'est pas modifié.
- Même album, autre édition dans le même dossier (« Grand National (Bonus Disc) », « Three (Australian Edition) », « Vessel (Bonus Tracks Version) ») : rangé avec le reste de l'album par défaut, tag album inchangé ; plus de « Ne pas toucher » pour tout l'album.

#### Nouveau en 1.6.5 (garder la meilleure qualité)
- Quand deux fichiers différents du même morceau finiraient avec le même nom dans le même dossier, le logiciel garde la meilleure version : sans perte (FLAC, ALAC, WAV, AIFF) avant compressé (MP3, AAC, WMA), puis plus de bits, puis débit nettement plus haut. Les deux doivent avoir la même durée (à 2 s près).
- La moins bonne n'est jamais supprimée : elle va dans `_RangeurMusique\Mis de côté\<chemin d'origine>`, et l'annulation la remet.
- Les albums gardés exprès dans plusieurs formats (« Album [MP3] », « Album [FLAC] ») ne sont pas concernés.
- Avec « 01 - Titre » coché, si plusieurs fichiers d'un album ont le même titre dans les tags (ex. « CDImage »), ils gardent leur nom actuel (sans les « 0 - ») au lieu d'être bloqués.

#### Nouveau en 1.7.0 (doublons de moindre qualité)
- Option cochée par défaut : « Doublons de moindre qualité → Bureau\Doublons musique ».
- Même morceau = même artiste + même titre + même durée (à 2 s près). Les titres génériques (« CDImage », « Track 1 ») ne sont pas comparés.
- On garde la meilleure version (sans perte avant compressé, puis bits, fréquence, débit ; ALAC 16/24 bits reconnus) et en plus la meilleure copie lisible par l'autoradio : MP3 d'abord, sinon AAC .m4a ou WMA, jusqu'à 320 kb/s et 48 kHz (format lu par la plupart des autoradios en USB ; ni FLAC, ni WAV, ni ALAC, ni AIFF).
- Seuls partent les albums en double (le même album existe ailleurs) et les morceaux isolés. Un morceau aussi présent sur un best-of ou une compilation reste, pour ne pas trouer les albums. Les albums « Ne pas toucher » ne sont jamais concernés.
- À qualité égale : on garde celui qui est déjà bien rangé, puis le dossier le plus complet, puis le nom de dossier le plus simple.
- Les doublons sont déplacés (copie vérifiée par SHA-256 puis effacement de l'original quand le Bureau est sur un autre disque), journalisés, comptés dans la vérification avant/après et remis en place par « Annuler ». Une fois vérifié, tu supprimes toi-même le dossier du Bureau.
- Après un premier rangement, une 2e simulation peut proposer de redonner le nom simple à un album gardé (ex. « [2007] Grand National » → « Grand National »).

#### Nouveau en 1.7.1
- Deux copies compressées à moins de 10 % de débit l'une de l'autre (190 et 191 kb/s) sont de même qualité : c'est la règle « à qualité égale » qui choisit, pour tout l'album d'un coup (avant, l'album pouvait être coupé en deux et rien n'était proposé).
- La copie gardée pour l'autoradio n'est plus jamais écartée par la règle « même nom, meilleure qualité » : si une autre copie équivalente existe, c'est elle qui devient la copie autoradio.

#### Nouveau en 1.8.0 (tags des WAV, conversion FLAC)
- Pourquoi les WAV perdaient leurs tags : le logiciel de tags ajoute un nouveau bloc ID3 à la fin du fichier à chaque enregistrement, sans retirer l'ancien (jusqu'à 23 versions dans un même fichier), cache parfois les anciens dans des blocs « JUNK » et décale les blocs. Chaque lecteur lit alors une version différente, ou aucune.
- Case « WAV : réunir les tags des deux zones (INFO et ID3) » (cochée) : le logiciel lit toutes les versions, garde pour chaque champ la valeur la plus récente, et réécrit le WAV proprement avec les deux zones identiques et complètes. Le son n'est pas touché (empreinte SHA-256 du son comparée). Le rangement se fait sur ces valeurs.
- Case « Convertir les WAV en FLAC » (décochée) : encodeur officiel FLAC 1.5.0 (xiph.org) embarqué, niveau 8. Contrôles : empreinte MD5 du son du WAV = celle stockée dans le FLAC, puis décodage complet du FLAC (flac -t). Tous les tags (y compris paroles, ReplayGain, champs JRiver) et la pochette sont repris. Pas de conversion si le même album existe déjà en FLAC.
- Dans les deux cas, le WAV d'origine part dans Bureau\WAV d'origine (même arborescence) : rien n'est supprimé, « Annuler » remet tout comme avant. Relancer une simulation après une conversion : les dossiers « [WAV] » sont alors renommés.
- Licences de l'encodeur FLAC : `lib/flac/licences/`.

#### Nouveau en 1.8.1
- Titres écrits avec l'album ou l'artiste devant (« 01 Pathologic 2 OST - Plague Awake Here ») : reconnus comme le même morceau que « Plague Awake Here » (albums en plusieurs formats, albums éclatés, doublons).
- Plusieurs dossiers sous le même nom d'album : comparés deux à deux. Ceux qui ont les mêmes morceaux (ou des morceaux complémentaires) restent ensemble, ceux qui ont d'autres morceaux sous les mêmes numéros restent séparés, et deux exemplaires dans le même format ne vont jamais dans le même dossier.

#### Nouveau en 1.9.0 (structure des fichiers, tous les formats)
- Case « Contrôler la structure de tous les fichiers audio… » (cochée) : chaque fichier est analysé, quel que soit son format. Une structure abîmée autour du son est réécrite au propre, sans toucher au son :
  - FLAC : bloc de tags non marqué « dernier », blocs insérés, ID3 devant ou tags à la fin ; vérifié par décodage complet.
  - MP3/MP2 : plusieurs ID3 empilés (fusionnés, aucun champ perdu), restes d'en-tête RIFF ou Xing devant le son, déchets à la fin, en-tête Xing manquant sur un VBR (recréé : durée juste).
  - M4A/ALAC/AAC : ID3 devant, déchets à la fin, table de positions du son décalée.
  - WMA, WAV, AIFF : tailles d'en-tête fausses, octet de bourrage manquant, déchets à la fin, ID3 en double.
  - Ogg Vorbis, Opus, Speex, Ogg FLAC : pages renumérotées, déchets entre pages, ID3 parasites.
  - APE, WavPack, Musepack, TTA, OptimFROG, AAC brut : tags en double ou mal placés.
  - DSF, DFF (DSD) : tailles fausses, ID3 en double. MKA : tailles fausses, déchets à la fin.
- Contrôle : le fichier réparé est relu, et l'empreinte SHA-256 du son doit être identique à celle d'avant. Sinon rien n'est remplacé.
- L'original va dans `Bureau\Fichiers d'origine` (même arborescence). Annulable comme le reste. Aussi fait dans les albums « Ne pas toucher » (le fichier reste à sa place).
- Son lui-même abîmé (fichier coupé, page Ogg corrompue…) : signalé (filtre « Son abîmé »), jamais modifié.
- Lecture des tags ajoutée pour TTA, OptimFROG, DFF, Speex, Ogg FLAC, MKA écrits par ffmpeg, WavPack avec « album_artist ». DSD jamais comparé à du PCM pour les doublons.
- Ligne de commande : `--structure <dossier originaux>` pour simuler/appliquer, `--cli structure <dossier> <sortie> [<dossier réparés>]`.

#### Nouveau en 1.9.1
- « Ranger pour de vrai » n'était actif que s'il y avait des fichiers à déplacer : il l'est maintenant aussi quand il n'y a que des réparations (structure, WAV), des tags ou des dossiers à traiter.

#### Nouveau en 1.9.2
- Le logiciel s'appelle maintenant **Music Sorter** (`MusicSorter.exe`). Les dossiers internes gardent leur nom (`_RangeurMusique` dans la bibliothèque, `%LOCALAPPDATA%\RangeurMusique`, `%APPDATA%\RangeurMusique`) : réglages, journaux et annulations des versions précédentes restent valables.

#### Nouveau en 1.10.0 (plus de son coupé, mises à jour)
- Réparation et conversion FLAC : un fichier dont l'en-tête annonce moins de son qu'il n'en contient (WAV, AIFF, WMA, DSF, DFF, MKA) n'est plus coupé. Quand des octets inconnus suivent le son, le fichier est signalé et laissé tel quel.
- MP3 et Ogg : le son est retrouvé même après un trou de plusieurs Mo. Une page Ogg abîmée n'est plus retirée.
- WAV avec plusieurs blocs de son : plus converti en FLAC (seul le premier bloc était pris).
- M4A fragmenté avec un tag ID3 devant : signalé, plus réécrit.
- DFF à la taille impossible : l'analyse ne tourne plus sans fin.
- À chaque lancement, le logiciel regarde sur GitHub si une version plus récente est publiée et propose de l'installer. Rien n'est installé sans ton accord ; le fichier téléchargé est vérifié (taille, SHA-256, version). Sans Internet, rien ne s'affiche.

#### Nouveau en 1.10.1 (« 00 - » dans les albums laissés en place)
- « Enlever « 00 - » devant les noms de fichiers » s'applique aussi aux albums laissés en place (« Ne pas toucher », « À vérifier », infos manquantes) : le fichier est renommé dans son dossier, rien d'autre ne change (pas de « 01 - Titre », pas de tags). Journalisé et annulable.

#### Nouveau en 1.10.2 (« 00 - » dans les titres)
- « Enlever « 00 - » » s'applique aussi au titre enregistré dans les tags (« 00 - Foster The People - Imagination » → « Foster The People - Imagination »), albums laissés en place compris. Il faut au moins deux zéros et un tiret entouré d'espaces : « 0.0.7 (Shanty Town) » n'est pas touché. Pas touchés non plus : les fichiers à plusieurs titres, et les WAV, sauf s'ils sont réparés ou convertis en FLAC. Listé dans la simulation, journalisé et annulable.
- « Annuler un rangement… » fonctionne aussi quand le rangement n'a changé que des tags (avant : « Rien à faire »).

### Licence
Code de Music Sorter : licence MIT (fichier `LICENSE`). Les composants tiers gardent leur propre licence (voir ci-dessus).

## English

Sorts a music library into `Artist\Album\` folders using the tags, the file names and the current folder names.
A single file: `MusicSorter.exe` (Windows 10/11, .NET Framework 4.8, already part of Windows). No administrator rights needed. The interface is in French.

### Usage
1. **Bibliothèque** (library): pick the folder (remembered for next time). **Ranger dans** (sort into): empty = sort inside the library.
2. **1. Analyser** (read only): each album gets a status.
   - *Déjà rangé* (already sorted): nothing moves.
   - *À déplacer* (to move): tags and folder agree, only the location changes (loose files, "Inconnu", folder names with [FLAC], year, "CD 1"…).
   - *À vérifier* (to check): tags and folder disagree, doubtful compilation, two different albums with the same name, or several copies of the same album. Shown first.
   - *Infos manquantes* (missing info): nothing usable, left in place unless you type artist/album.
   - **Chercher les albums inconnus (Internet)** (button, never automatic): for tracks without an album, looks up the original album on MusicBrainz (one request per second). The result is only used for the folder name; the album tag is not filled. Results cached in `%LOCALAPPDATA%\RangeurMusique\albums-trouves.tsv`.
   For each album, on the right: choose "Tags", "Dossier actuel" (current folder), "Ne pas toucher" (don't touch), or type artist/album yourself. Bulk choice on several selected rows (Shift/Ctrl + click, "Tout sélectionner" or Ctrl+A). Double-click opens the folder.
3. **2. Simuler** (simulate): lists every file that would move, the final tree, and the tag case corrections. Nothing is touched. "Exporter le rapport" exports everything as text.
4. **3. Ranger pour de vrai** (sort for real): only after an up-to-date simulation (any change of choice requires a new simulation).
5. **Annuler un rangement…** (undo): pick the journal (`_RangeurMusique\journal-….tsv` in the library, copy in `%LOCALAPPDATA%\RangeurMusique\journaux`). The undo is simulated, then confirmed.

### Guarantees
- No file is deleted or overwritten. Only folders that became empty are removed (option), and recreated on undo.
- Tags: only artist, album artist, album and title are changed, to match the sorting: capitals ("hooray for boobies" → "Hooray For Boobies"), one spelling per artist, album of the folder mates; and the title, only to remove a leading "00 - " (checked by default, also in albums left in place). Done during the real run, after the moves; no other tag is touched; a tag changed in the meantime is left alone. Every change is written to the journal (old and new value) and undo restores the old values.
- File names: a leading "00 - " is removed (checked by default), also in albums left in place, where the file is renamed inside its own folder; "01 - Title" only if that option is checked (unchecked by default). Name already taken at the destination by a different file: the file stays where it is (listed). Identical copy (same SHA-256): left in place and listed.
- Every move is written to the journal *before* it happens. Same disk = plain rename. Other disk = copy, SHA-256 check, then the original is removed only if the copy is identical.
- A file modified since the simulation is not touched. Final check: number of files before/after and size of every moved file.

### Sorting rules
- Artist = album artist from the tags, otherwise the track artist (without "feat."). Several artists without an album artist = "Various Artists" (to check).
- Album = album tag, without "CD 1", "Disc 2", "(3)" when that is the disc number. Multi-disc albums: `CD1`, `CD2` subfolders (option).
- Disagreement with the tags: as soon as one track has an artist or album in its tags that contradicts its current folder or the artist written in its file name (title and track number don't count), or the proposal would go against its tags, the whole album is set to "Ne pas toucher" by default ("À vérifier", with the number of tracks involved and the reason). Proposals remain available.
  - Not a disagreement: a folder that adds detail to the album tag without contradicting it ("[2000] JBT [EP]" for album "JBT"); a file name that gives the performer when the tag artist is only the game or film name.
  - Still a disagreement: the album tag is just the artist's name and the folder says more.
- Folder mates (proposal, not default): a few tracks of a folder have another album in their tags while at least 2/3 of the folder (3 tracks minimum) agree: "Copains du dossier" sorts them with the majority and sets their album tag accordingly; "Tags" keeps them apart.
- Same artist/album spelled differently ("ASM" / "A.S.M"): one spelling, the most frequent; the form with "The" always wins.
- Formats: never a file type (FLAC, MP3, WAV…) in a folder name, except when the same album exists in several formats: one folder per format, `Artist\Album [FLAC]`, `Artist\Album [MP3]`. Old "[FLAC]", "Mp3 320 kbps"… mentions in folder names are removed.
- Covers, .cue, .log, .nfo follow their album. Files without album: `Artist\Inconnu`.
- Capitals: every all-lowercase word gets a capital, in artist and album folder names and in the tags. Words that already have a capital (AC/DC, iTunes) and "feat.", "ft.", "vs." are unchanged. An existing folder whose case only changes is renamed.
- Characters forbidden by Windows are replaced (`:` → ` -`, `?` and `*` removed…), paths over 259 characters are left in place.

### Duplicates, WAV and file repair
- Lower-quality duplicates (same artist, title and duration ±2 s) go to `Desktop\Doublons musique` (option): the best version is kept (lossless before lossy, then bit depth, sample rate, bitrate), plus the best car-radio-compatible copy (MP3, otherwise AAC .m4a or WMA, up to 320 kb/s and 48 kHz). Albums kept on purpose in several formats are never touched.
- WAV: tags scattered in the INFO and ID3 zones (some taggers append a new ID3 block at each save) are merged, newest value per field, and the WAV is rewritten cleanly with sound verified identical. Optional conversion to FLAC (official FLAC 1.5.0 encoder embedded, MD5 and full decode checks). Originals go to `Desktop\WAV d'origine`.
- File structure (1.9.0, checked by default): every file is analysed whatever its format (FLAC, MP3/MP2, M4A/ALAC/AAC, WMA, WAV, AIFF, Ogg Vorbis/Opus/Speex/FLAC, APE, WavPack, Musepack, TTA, OptimFROG, DSF/DFF, MKA). A damaged structure around the sound (stacked ID3 tags, junk before or after the sound, missing VBR Xing header, wrong sizes, unflagged last FLAC metadata block, shifted MP4 chunk offsets…) is rewritten cleanly; the repaired file is re-read and the SHA-256 of the sound must be identical (FLAC: full decode), otherwise nothing is replaced. Originals go to `Desktop\Fichiers d'origine`; undoable. Damaged sound itself (cut file, unreadable data inside the stream) is only reported, never modified.
- All of this is journaled and undone by "Annuler un rangement…".

### Building
C# WinForms, .NET Framework 4.8. With the .NET SDK (6 or later, Windows or Linux): `dotnet build -c Release` → `bin/Release/net48/MusicSorter.exe`, a single file (TagLib# and the FLAC encoder are embedded as resources).

Command line mode for tests: `MusicSorter.exe --cli simuler|appliquer <folder> <report> [--renommer] [--doublons <folder>] [--wav <originals folder>] [--flac] [--structure <originals folder>]`, `--cli annuler <journal> <report>`, `--cli qualite <folder> <output>`, `--cli structure <folder> <output> [<repaired folder>]`.

### Third-party components
- [TagLib#](https://github.com/mono/taglib-sharp) 2.3.0 (`lib/TagLibSharp.dll`): LGPL 2.1.
- [FLAC](https://xiph.org/flac/) 1.5.0, official Win32/Win64 `flac.exe` and `libFLAC.dll` (`lib/flac/`): tools under GPL, library under the Xiph BSD licence; texts in `lib/flac/licences/`. Run as a separate program, extracted to `%LOCALAPPDATA%\RangeurMusique`.

### Version history
The detailed history is in the French section above. Highlights: 1.6 cached covers set aside, case rules, "The" kept; 1.7 lower-quality duplicates; 1.8 WAV tags merged and optional FLAC conversion; 1.9.0 structure check and repair for every audio format; 1.9.1 "sort for real" enabled when only repairs are pending; 1.9.2 renamed **Music Sorter** (internal folders keep their old `RangeurMusique` names so settings, journals and undo from earlier versions keep working); 1.10.0 repairs and FLAC conversion no longer cut sound when a header announces too little of it (such files are reported and left alone), and the program checks GitHub for a newer release at every start (installed only if you agree, after a SHA-256 check); 1.10.1 "remove 00 - " also applies to albums left in place (file renamed inside its own folder, nothing else changes, undoable); 1.10.2 the same option also removes "00 - " from the title tag, and undo now works for runs that only changed tags.

### Licence
Music Sorter code: MIT licence (`LICENSE` file). Third-party components keep their own licences (see above).
