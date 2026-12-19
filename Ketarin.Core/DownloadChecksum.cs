using System.Security.Cryptography;
using System.Xml.Linq;

internal sealed record DownloadChecksum(HashAlgorithmName Algorithm, string Expected)
{
    private static readonly HashAlgorithmName Crc32 = new("CRC32");
    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(value =>
    {
        var crc = (uint)value;
        for (var bit = 0; bit < 8; bit++)
            crc = (crc >> 1) ^ ((crc & 1) != 0 ? 0xEDB88320u : 0);
        return crc;
    }).ToArray();

    public static async Task<DownloadChecksum?> ReadAsync(
        XElement job, JobVariables variables, CancellationToken cancellationToken, bool forCheck = false)
    {
        var type = (string?)job.Element("HashType");
        if (type is null or "" or "None")
            return null;

        var (algorithm, length) = type switch
        {
            "Crc" => (Crc32, 8),
            "Md5" => (HashAlgorithmName.MD5, 32),
            "Sha1" => (HashAlgorithmName.SHA1, 40),
            "Sha256" => (HashAlgorithmName.SHA256, 64),
            "Sha512" => (HashAlgorithmName.SHA512, 128),
            _ => throw new InvalidDataException($"Unsupported download hash type '{type}'."),
        };
        var name = ((string?)job.Element("HashVariable"))?.Trim().Trim('{', '}');
        if (string.IsNullOrWhiteSpace(name))
        {
            if (forCheck)
                return null;
            throw new InvalidDataException("The job specifies a checksum type but has no checksum variable.");
        }

        var expected = (await variables.ExpandAsync("{" + name + "}", cancellationToken, keepUnknown: forCheck)).Trim();
        if (forCheck && expected.Length == 0)
            return null;
        var lengthIsValid = algorithm == Crc32 ? expected.Length is >= 2 and <= 8 : expected.Length == length;
        if (!lengthIsValid || !expected.All(char.IsAsciiHexDigit))
        {
            // Legacy checks treat a nonempty value that cannot match the file digest as a mismatch.
            if (forCheck)
                return new DownloadChecksum(algorithm, expected);
            throw new InvalidDataException($"Variable '{name}' does not contain a valid {algorithm} checksum.");
        }
        return new DownloadChecksum(algorithm, expected.PadLeft(length, '0'));
    }

    public async Task<bool> MatchesAsync(string path, string sha256, CancellationToken cancellationToken)
    {
        if (Algorithm == HashAlgorithmName.SHA256)
            return string.Equals(Expected, sha256, StringComparison.OrdinalIgnoreCase);

        await using var stream = File.OpenRead(path);
        if (Algorithm == Crc32)
        {
            var buffer = new byte[64 * 1024];
            var crc = uint.MaxValue;
            int count;
            while ((count = await stream.ReadAsync(buffer, cancellationToken)) != 0)
            {
                for (var index = 0; index < count; index++)
                    crc = (crc >> 8) ^ CrcTable[(byte)(crc ^ buffer[index])];
            }
            return string.Equals(Expected, (~crc).ToString("X8"), StringComparison.OrdinalIgnoreCase);
        }
        var hash = await CryptographicOperations.HashDataAsync(Algorithm, stream, cancellationToken);
        return string.Equals(Expected, Convert.ToHexString(hash), StringComparison.OrdinalIgnoreCase);
    }
}
