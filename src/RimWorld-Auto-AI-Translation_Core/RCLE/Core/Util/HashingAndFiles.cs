using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Rcle.Core.Util
{
    public static class RcleHashing
    {
        public static string Sha256Hex(string text)
        {
            if (text == null) text = "";
            using (var sha = SHA256.Create())
            {
                byte[] bytes = Encoding.UTF8.GetBytes(text);
                return ToHex(sha.ComputeHash(bytes));
            }
        }

        public static string Sha256Hex(byte[] bytes)
        {
            if (bytes == null) bytes = new byte[0];
            using (var sha = SHA256.Create())
            {
                return ToHex(sha.ComputeHash(bytes));
            }
        }

        public static string Sha256FileHex(string path)
        {
            if (!File.Exists(path)) return "";
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(path))
            {
                return ToHex(sha.ComputeHash(stream));
            }
        }

        public static string ToHex(byte[] bytes)
        {
            if (bytes == null) return "";
            var sb = new StringBuilder(bytes.Length * 2);
            for (int i = 0; i < bytes.Length; i++) sb.Append(bytes[i].ToString("x2"));
            return sb.ToString();
        }

        public static string ShortHex(string input, int length = 16)
        {
            string full = Sha256Hex(input ?? "");
            if (length < 1) return "";
            if (length >= full.Length) return full;
            return full.Substring(0, length);
        }

        public static string NormalizePath(string path)
        {
            return (path ?? "").Replace('\\', '/').TrimStart('/');
        }
    }

    /// <summary>
    /// Deterministic locator-based identifiers. The id must not depend on the text content so that
    /// editing a source string keeps the id and invalidates the old translation via SourceHash.
    /// </summary>
    public static class RcleIds
    {
        public static string UnitId(string packageId, string sourceKind, string sourceFile, string defType, string defName, string fieldPath, int occurrenceIndex)
        {
            string norm = (packageId ?? "").Trim().ToLowerInvariant()
                + "|" + (sourceKind ?? "") + "|" + RcleHashing.NormalizePath(sourceFile ?? "").ToLowerInvariant()
                + "|" + (defType ?? "") + "|" + (defName ?? "") + "|" + (fieldPath ?? "") + "|" + occurrenceIndex;
            return "u_" + RcleHashing.ShortHex(norm, 20);
        }

        public static string TermId(string packageId, string sourceTerm, string senseId)
        {
            string norm = (packageId ?? "").Trim().ToLowerInvariant() + "|" + NormalizeTermKey(sourceTerm) + "|" + NormalizeSenseKey(senseId);
            return "t_" + RcleHashing.ShortHex(norm, 20);
        }

        public static string ConflictId(string packageId, string sourceTerm, string senseId, string proposedTarget, int version)
        {
            string norm = (packageId ?? "").Trim().ToLowerInvariant() + "|" + NormalizeTermKey(sourceTerm) + "|" + NormalizeSenseKey(senseId) + "|" + (proposedTarget ?? "").Trim() + "|" + version;
            return "c_" + RcleHashing.ShortHex(norm, 16);
        }

        public static string BatchId(int index)
        {
            return "batch_" + index.ToString("000");
        }

        public static string NormalizeTermKey(string term)
        {
            return (term ?? "").Trim().ToLowerInvariant();
        }

        public static string NormalizeSenseKey(string senseId)
        {
            if (string.IsNullOrWhiteSpace(senseId)) return "";
            var sb = new StringBuilder(senseId.Length);
            foreach (char c in senseId.Trim().ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(c)) sb.Append(c);
                else if (c == '_' || c == '-' || c == '.') sb.Append(c);
                else if (char.IsWhiteSpace(c)) sb.Append('_');
            }
            return sb.ToString().Trim('_', '-', '.');
        }
    }
}

namespace Rcle.Core.Util
{
    /// <summary>Atomic UTF-8 text writes used for all RCLE data files (never touch the original mod).</summary>
    public static class RcleAtomicFile
    {
        public static void WriteAllText(string path, string content, bool backupExisting = true)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentException("path is required", "path");
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            string tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(tmp, content ?? "", new UTF8Encoding(false));
            try
            {
                if (File.Exists(path))
                {
                    if (backupExisting)
                    {
                        string bak = path + ".bak";
                        try
                        {
                            File.Copy(path, bak, true);
                        }
                        catch { }
                    }
                    try
                    {
                        File.Replace(tmp, path, null);
                    }
                    catch
                    {
                        File.Delete(path);
                        File.Move(tmp, path);
                    }
                }
                else
                {
                    File.Move(tmp, path);
                }
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        public static void AppendLine(string path, string line)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            using (var fs = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read))
            {
                // Crash recovery: a previous partial line may not end with '\n'. Start the new
                // entry on a fresh line so it is still readable when the broken tail is skipped.
                if (fs.Length > 0)
                {
                    fs.Seek(-1, SeekOrigin.End);
                    int last = fs.ReadByte();
                    if (last != '\n')
                    {
                        fs.Seek(0, SeekOrigin.End);
                        fs.WriteByte((byte)'\n');
                    }
                }
                fs.Seek(0, SeekOrigin.End);
                byte[] bytes = new UTF8Encoding(false).GetBytes((line ?? "") + "\n");
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(true);
            }
        }

        public static void CopyDirectory(string sourceDir, string destDir)
        {
            if (!Directory.Exists(sourceDir)) return;
            Directory.CreateDirectory(destDir);
            foreach (string file in Directory.GetFiles(sourceDir))
            {
                string dest = Path.Combine(destDir, Path.GetFileName(file));
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                File.Copy(file, dest, true);
            }
            foreach (string sub in Directory.GetDirectories(sourceDir))
            {
                CopyDirectory(sub, Path.Combine(destDir, Path.GetFileName(sub)));
            }
        }
    }
}
