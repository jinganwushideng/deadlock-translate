using System.Buffers.Binary;
using System.Security.Cryptography;

namespace DeadlockTranslate;

internal sealed partial class ReleaseUpdates
{
    // DLTDEL01 is an instruction stream over one exact installer. It contains no paths or commands.
    // Each record copies a bounded range from the old EXE or carries literal bytes (offset -1).
    private const int DeltaHeaderSize = 88;
    private const int MaxDeltaRecords = 131072;
    private static long MaxDeltaBytes(long targetBytes) => targetBytes * 4 / 5;

    private ReleaseSource DeltaSource(string version, string source)
    {
        var name = $"{InstallerStem(lite)}-{current}-to-{version}.dltpatch";
        var url = ReleaseAssetUrl(version, lite, name, source);
        return new(source, new(url, 0, null), new(url + ".sha256", 0, null));
    }

    private async Task<string?> DeltaChecksum(ReleaseSource source, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try { return (await ReadChecksum(source, timeout.Token)).Digest; }
        catch (Exception e) when (!ct.IsCancellationRequested && NetworkFailure(e)) { return null; }
    }

    private void Transfer(string kind, string? source, long bytes)
    {
        lock (gate) {
            downloadKind = kind;
            downloadSource = source;
            transferSize = bytes;
            downloaded = 0;
        }
    }

    private async Task<bool> TryDelta(DeltaBase basis, UpdateRelease release, CheckedSource[] checks, string expected, string part, CancellationToken ct)
    {
        var size = Sources(release)[0].Installer.Bytes;
        if (MaxDeltaBytes(size) < DeltaHeaderSize + 8) return false;
        try {
            using var file = await OpenInstallerForVerification(basis.Path, ct);
            if (file.Length is < 2 or > MaxInstallerBytes) return false;
            var sources = checks.Where(c => SameDigest(c.Digest, expected)).OrderByDescending(c => c.SampleSpeed)
                .Select(c => DeltaSource(release.Version, c.Source.Name)).ToArray();
            if (sources.Length == 0) return false;
            Transfer("delta", null, 0);
            var digests = await Task.WhenAll(sources.Select(s => DeltaChecksum(s, ct)));
            ct.ThrowIfCancellationRequested();
            var distinct = digests.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (distinct.Length != 1) return false;
            var baseHash = await SHA256.HashDataAsync(file, ct);
            if (basis.Digest != null && !HashEquals(baseHash, basis.Digest)) return false;
            for (int i = 0; i < sources.Length; i++) {
                if (digests[i] == null) continue;
                ct.ThrowIfCancellationRequested();
                try {
                    await ApplyDelta(sources[i], distinct[0], file, baseHash, size, expected, part, ct);
                    return true;
                } catch (Exception e) when (!ct.IsCancellationRequested && (NetworkFailure(e) || LocalFailure(e))) {
                    NoLinks(part);
                    File.Delete(part);
                }
            }
        } catch (Exception e) when (!ct.IsCancellationRequested && LocalFailure(e)) { }
        return false;
    }

    private async Task ApplyDelta(ReleaseSource source, string patchHash, FileStream basis, byte[] baseHash,
        long targetSize, string targetHash, string part, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(45));
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        idle.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await GetAsset(source, false, idle.Token);
        var length = response.Content.Headers.ContentLength;
        var limit = MaxDeltaBytes(targetSize);
        if (length > limit || length < DeltaHeaderSize + 8) throw new IOException("增补包大小不符。");
        await using var input = new BufferedStream(await response.Content.ReadAsStreamAsync(idle.Token), 65536);
        using var patch = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var result = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long received = 0;

        async Task ReadPatch(Memory<byte> buffer)
        {
            if (received + buffer.Length > limit) throw new IOException("增补包越界。");
            idle.CancelAfter(TimeSpan.FromSeconds(30));
            await input.ReadExactlyAsync(buffer, idle.Token);
            patch.AppendData(buffer.Span);
            received += buffer.Length;
            lock (gate) downloaded = received;
        }

        var header = new byte[DeltaHeaderSize];
        await ReadPatch(header);
        var declared = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(20));
        if (!header.AsSpan(0, 8).SequenceEqual("DLTDEL01"u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8)) != (lite ? 1 : 0) ||
            BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12)) != basis.Length ||
            BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(16)) != targetSize ||
            declared < DeltaHeaderSize + 8 || declared > limit || length.HasValue && declared != length ||
            !header.AsSpan(24, 32).SequenceEqual(baseHash) ||
            !header.AsSpan(56, 32).SequenceEqual(Convert.FromHexString(targetHash)))
            throw new IOException("增补包与现有安装器或目标版本不匹配。");
        limit = declared;
        Transfer("delta", source.Name, declared);
        NoLinks(part);
        await using var output = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
        var record = new byte[8];
        var bytes = new byte[65536];
        long written = 0;
        int count = 0;
        while (written < targetSize) {
            if (++count > MaxDeltaRecords) throw new IOException("增补包记录过多。");
            await ReadPatch(record);
            int offset = BinaryPrimitives.ReadInt32LittleEndian(record);
            int remaining = BinaryPrimitives.ReadInt32LittleEndian(record.AsSpan(4));
            if (offset < -1 || remaining <= 0 || remaining > targetSize - written ||
                (offset < 0 ? remaining > limit - received : remaining > basis.Length - offset))
                throw new IOException("增补包数据范围无效。");
            if (offset >= 0) basis.Position = offset;
            while (remaining > 0) {
                ct.ThrowIfCancellationRequested();
                int size = Math.Min(bytes.Length, remaining);
                var block = bytes.AsMemory(0, size);
                if (offset == -1) await ReadPatch(block);
                else await basis.ReadExactlyAsync(block, timeout.Token);
                if (written == 0 && bytes[0] != 'M' || written < 2 && written + size >= 2 && bytes[1 - (int)written] != 'Z')
                    throw new IOException("还原结果不是安装包。");
                result.AppendData(block.Span);
                await output.WriteAsync(block, timeout.Token);
                remaining -= size;
                written += size;
            }
        }
        idle.CancelAfter(TimeSpan.FromSeconds(30));
        if (received != limit || await input.ReadAsync(bytes.AsMemory(0, 1), idle.Token) != 0 ||
            !HashEquals(patch.GetHashAndReset(), patchHash) || !HashEquals(result.GetHashAndReset(), targetHash))
            throw new IOException("增补包或还原结果未通过校验。");
        output.Flush(true);
    }
}
