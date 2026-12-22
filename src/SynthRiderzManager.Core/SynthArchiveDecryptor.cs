using System;
using System.IO;
using ICSharpCode.SharpZipLib.Zip;

namespace SynthRiderzManager.Core
{
    /// <summary>
    /// Reads standard ZipCrypto/AES entries with a caller-supplied password. The password is
    /// never persisted or logged.
    /// </summary>
    public static class SynthArchiveDecryptor
    {
        public static bool TryReadEntry(
            string archivePath,
            string entryName,
            string password,
            out byte[]? data,
            out string? method)
        {
            data = null;
            method = null;
            if (string.IsNullOrEmpty(password))
            {
                return false;
            }

            try
            {
                using var zip = new ZipFile(archivePath);
                zip.Password = password;
                ZipEntry? entry = zip.GetEntry(entryName);
                if (entry == null || !entry.IsCrypted)
                {
                    return false;
                }

                method = entry.AESKeySize > 0 ? "AES" : "ZipCrypto";
                using Stream stream = zip.GetInputStream(entry);
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                data = buffer.ToArray();
                return true;
            }
            catch (Exception e) when (e is ZipException || e is InvalidDataException || e is IOException)
            {
                return false;
            }
        }
    }
}
