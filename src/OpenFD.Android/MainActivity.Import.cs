using Android.App;
using Android.Content;
using Android.Database;
using Android.Provider;
using OpenFD.MG;
using Uri = Android.Net.Uri;

namespace OpenFD.Droid;

/// <summary>
/// Jeux dans le dossier propre à OpenFD (Android/data/org.openfd.game/files) : lisible sans aucune autorisation (règles
/// de Google Play : pas d'accès à tous les fichiers pour un jeu). Le joueur y copie le dossier du jeu depuis un PC (câble
/// USB), ou l'importe ici depuis l'appareil : il choisit le dossier dans le sélecteur d'Android, qui donne le droit de le
/// lire (sans chemin de fichier : par des adresses « content:// », trop lentes pour le jeu), et OpenFD le copie dans
/// son dossier (dans « &lt;nom&gt;.import », renommé à la fin : une copie interrompue n'est pas prise pour un jeu).
/// </summary>
public partial class MainActivity
{
    private const int PickImport = 43;
    private const string ImportSuffix = ".import";
    private volatile bool _importCancelled;

    /// <summary>Le dossier propre à OpenFD, où il cherche les jeux (et écrit son journal).</summary>
    private string OwnGamesDir() => GetExternalFilesDir(null)?.AbsolutePath ?? FilesDir!.AbsolutePath;

    private void OpenImportPicker()
    {
        Intent pick = new Intent(Intent.ActionOpenDocumentTree);
        StartActivityForResult(pick, PickImport);
    }

    /// <summary>Un fichier ou dossier vu par le sélecteur d'Android.</summary>
    private readonly record struct DocEntry(string Id, string Name, bool Dir, long Size);

    private List<DocEntry> Children(Uri tree, string docId)
    {
        List<DocEntry> list = new List<DocEntry>();
        Uri children = DocumentsContract.BuildChildDocumentsUriUsingTree(tree, docId)!;
        string[] columns =
        {
            DocumentsContract.Document.ColumnDocumentId,
            DocumentsContract.Document.ColumnDisplayName,
            DocumentsContract.Document.ColumnMimeType,
            DocumentsContract.Document.ColumnSize,
        };
        using ICursor? c = ContentResolver!.Query(children, columns, null, null, null);
        if (c == null)
            return list;
        while (c.MoveToNext())
        {
            string id = c.GetString(0) ?? "";
            string name = c.GetString(1) ?? "";
            bool dir = c.GetString(2) == DocumentsContract.Document.MimeTypeDir;
            long size = c.IsNull(3) ? 0 : c.GetLong(3);
            list.Add(new DocEntry(id, name, dir, size));
        }
        return list;
    }

    /// <summary>Dossier d'un jeu : il contient Data/design.pak.</summary>
    private bool IsGameDoc(Uri tree, string docId)
    {
        DocEntry data = Children(tree, docId).FirstOrDefault(e => e.Dir && e.Name.Equals("Data", StringComparison.OrdinalIgnoreCase));
        if (data.Id == null)
            return false;
        return Children(tree, data.Id).Any(e => !e.Dir && e.Name.Equals("design.pak", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Fichiers d'un dossier (et de ses sous-dossiers), avec leur chemin relatif.</summary>
    private void Collect(Uri tree, string docId, string rel, List<(string Rel, string Id, long Size)> files)
    {
        foreach (DocEntry e in Children(tree, docId))
        {
            if (_importCancelled)
                return;
            string path = rel.Length == 0 ? e.Name : rel + "/" + e.Name;
            if (e.Dir)
                Collect(tree, e.Id, path, files);
            else
                files.Add((path, e.Id, e.Size));
        }
    }

    /// <summary>Dossier choisi pour l'import (null : annulé, retour à la question).</summary>
    private void ImportPicked(Uri? tree)
    {
        if (tree == null)
        {
            AskGameFolder();
            return;
        }
        _importCancelled = false;
        AlertDialog progress = new AlertDialog.Builder(this).SetTitle("Open Fire Department")!
            .SetMessage(T("AndroidImportScan", "Looking for the files to import…"))!
            .SetCancelable(false)!
            .SetNegativeButton(T("AndroidCancel", "Cancel"), (_, _) => _importCancelled = true)!
            .Create()!;
        progress.Show();
        Task.Run(() =>
        {
            string? error = null;
            bool done = false;
            string own = OwnGamesDir();
            try
            {
                // les jeux du dossier choisi : lui-même, ou ses sous-dossiers (les deux jeux)
                string rootId = DocumentsContract.GetTreeDocumentId(tree)!;
                List<(string Name, string Id)> games = new List<(string Name, string Id)>();
                if (IsGameDoc(tree, rootId))
                    games.Add((RootName(tree, rootId), rootId));
                else
                    foreach (DocEntry e in Children(tree, rootId).Where(e => e.Dir))
                        if (IsGameDoc(tree, e.Id))
                            games.Add((e.Name, e.Id));
                if (games.Count == 0)
                {
                    RunOnUiThread(() =>
                    {
                        progress.Dismiss();
                        Ask(T("AndroidNoGame", "This folder contains neither Fire Department 2 nor Fire Department 3 (choose the folder of one game, containing “Data” with design.pak, or the folder containing the folders of both games)") + ".",
                            T("AndroidOtherFolder", "Choose another folder"), OpenImportPicker, T("AndroidDemo", "Demo"), StartDemo);
                    });
                    return;
                }
                // la liste des fichiers, puis la place
                List<(string Game, List<(string Rel, string Id, long Size)> Files)> plan = new List<(string Game, List<(string Rel, string Id, long Size)> Files)>();
                foreach ((string name, string id) in games)
                {
                    List<(string Rel, string Id, long Size)> files = new List<(string Rel, string Id, long Size)>();
                    Collect(tree, id, "", files);
                    plan.Add((name, files));
                }
                if (_importCancelled)
                    throw new OperationCanceledException();
                long total = plan.Sum(p => p.Files.Sum(f => f.Size));
                Directory.CreateDirectory(own);
                long free = new Android.OS.StatFs(own).AvailableBytes;
                if (total + 200L * 1024 * 1024 > free)
                    throw new IOException(string.Format(T("AndroidNoSpace", "Not enough space on the device: {0} GB needed, {1} GB left."), Gb(total), Gb(free)));
                CrashLog.Note($"Android : import de {string.Join(", ", plan.Select(p => p.Game))} ({Gb(total)} Go, {plan.Sum(p => p.Files.Count)} fichiers)");
                // la copie, jeu par jeu, dans « <nom>.import », renommé à la fin
                long copied = 0;
                DateTime shown = DateTime.MinValue;
                byte[] buffer = new byte[1 << 20];
                foreach ((string game, List<(string Rel, string Id, long Size)> files) in plan)
                {
                    string temp = Path.Combine(own, game + ImportSuffix);
                    if (Directory.Exists(temp))
                        Directory.Delete(temp, true);
                    foreach ((string rel, string id, long _) in files)
                    {
                        string dest = Path.Combine(temp, rel);
                        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                        using Stream input = ContentResolver!.OpenInputStream(DocumentsContract.BuildDocumentUriUsingTree(tree, id)!)!;
                        using FileStream output = File.Create(dest);
                        int n;
                        while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            if (_importCancelled)
                                throw new OperationCanceledException();
                            output.Write(buffer, 0, n);
                            copied += n;
                            if ((DateTime.Now - shown).TotalMilliseconds > 300)
                            {
                                shown = DateTime.Now;
                                string text = string.Format(T("AndroidImporting", "Importing: {0} % ({1} / {2} GB)"), total > 0 ? copied * 100 / total : 100, Gb(copied), Gb(total));
                                RunOnUiThread(() => progress.SetMessage(text));
                            }
                        }
                    }
                    string final = Path.Combine(own, game);
                    if (Directory.Exists(final))
                        Directory.Delete(final, true);
                    Directory.Move(temp, final);
                }
                CrashLog.Note("Android : import terminé");
                done = true;
            }
            catch (OperationCanceledException)
            {
                CrashLog.Note("Android : import annulé");
            }
            catch (Exception e)
            {
                CrashLog.Note("Android : import : " + e);
                error = e.Message;
            }
            finally
            {
                // copie interrompue : effacée
                if (!done)
                    foreach (string temp in SafeDirs(own).Where(d => d.EndsWith(ImportSuffix, StringComparison.Ordinal)))
                        try
                        {
                            Directory.Delete(temp, true);
                        }
                        catch { }
            }
            RunOnUiThread(() =>
            {
                progress.Dismiss();
                if (done)
                    Relaunch(() => StartGame(FindGames(own)));
                else if (error != null)
                    Ask(string.Format(T("AndroidImportFailed", "The import failed: {0}"), error), T("AndroidOtherFolder", "Choose another folder"), OpenImportPicker, T("AndroidDemo", "Demo"), StartDemo);
                else
                    AskGameFolder();
            });
        });
    }

    private string RootName(Uri tree, string rootId)
    {
        using ICursor? c = ContentResolver!.Query(DocumentsContract.BuildDocumentUriUsingTree(tree, rootId)!,
            new[] { DocumentsContract.Document.ColumnDisplayName }, null, null, null);
        string? name = c != null && c.MoveToFirst() ? c.GetString(0) : null;
        return string.IsNullOrWhiteSpace(name) ? "Jeu" : name;
    }

    private static IEnumerable<string> SafeDirs(string dir)
    {
        try
        {
            return Directory.Exists(dir) ? Directory.GetDirectories(dir) : Array.Empty<string>();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static string Gb(long bytes) => (bytes / 1073741824.0).ToString("0.0");
}
