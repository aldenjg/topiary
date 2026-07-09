using System.Text;
using Topiary.Engine;

namespace Topiary.Engine.Tests;

public class MftScanEngineTests
{
    // ------------------------------------------------------------------
    // Byte-level parsing (runs everywhere, no admin needed)
    // ------------------------------------------------------------------

    [Fact]
    public void ParseRunList_DecodesPositiveAndNegativeDeltas()
    {
        // run 1: header 0x21 -> 1 length byte (4 clusters), 2 offset bytes (+0x1234)
        // run 2: header 0x11 -> 1 length byte (2 clusters), 1 offset byte (0xF8 = -8, sign-extended)
        var data = new byte[] { 0x21, 0x04, 0x34, 0x12, 0x11, 0x02, 0xF8, 0x00 };

        var runs = MftScanEngine.ParseRunList(data, 0, data.Length);

        Assert.Equal(2, runs.Count);
        Assert.Equal((0x1234L, 4L), runs[0]);
        Assert.Equal((0x1234L - 8, 2L), runs[1]);
    }

    [Fact]
    public void ParseRunList_MarksSparseRuns()
    {
        // header 0x01 -> 1 length byte (5 clusters), 0 offset bytes = sparse
        var data = new byte[] { 0x01, 0x05, 0x00 };

        var runs = MftScanEngine.ParseRunList(data, 0, data.Length);

        Assert.Equal((-1L, 5L), Assert.Single(runs));
    }

    [Fact]
    public void ApplyFixups_RestoresSectorTails()
    {
        var record = NewRecordHeader();
        record[510] = 0xDE; // original bytes that the fixup array must restore
        record[511] = 0xAD;
        record[1022] = 0xBE;
        record[1023] = 0xEF;
        SealFixups(record);

        Assert.True(MftScanEngine.ApplyFixups(record));
        Assert.Equal(0xDE, record[510]);
        Assert.Equal(0xAD, record[511]);
        Assert.Equal(0xBE, record[1022]);
        Assert.Equal(0xEF, record[1023]);
    }

    [Fact]
    public void ApplyFixups_RejectsTornRecord()
    {
        var record = NewRecordHeader();
        SealFixups(record);
        record[510] ^= 0xFF; // simulate a torn write: sector tail no longer matches the USN

        Assert.False(MftScanEngine.ApplyFixups(record));
    }

    [Fact]
    public void ParseRecord_ExtractsNameParentSizeAndFlags()
    {
        var record = BuildSyntheticFileRecord(
            fileName: "test.txt",
            parentFrn: 5,
            dataSize: 123_456,
            isDirectory: false);

        var records = new MftScanEngine.MftRecords(10);
        MftScanEngine.ParseRecord(record, 7, records);

        Assert.Equal(MftScanEngine.MftRecords.InUse, records.Flags[7]);
        Assert.Equal("test.txt", records.Name[7]);
        Assert.Equal(5, records.Parent[7]);
        Assert.Equal(123_456, records.Size[7]);
        Assert.Equal(1, records.ParsedFiles);
        Assert.Equal(0, records.ParsedDirs);
        Assert.Equal(123_456, records.ParsedBytes);
    }

    [Fact]
    public void ParseRecord_MarksDirectories()
    {
        var record = BuildSyntheticFileRecord("Folder", parentFrn: 5, dataSize: -1, isDirectory: true);

        var records = new MftScanEngine.MftRecords(10);
        MftScanEngine.ParseRecord(record, 3, records);

        Assert.Equal(MftScanEngine.MftRecords.InUse | MftScanEngine.MftRecords.Directory, records.Flags[3]);
        Assert.Equal("Folder", records.Name[3]);
        Assert.Equal(1, records.ParsedDirs);
        Assert.Equal(0, records.ParsedFiles);
    }

    [Fact]
    public void ParseRecord_IgnoresRecordsNotInUse()
    {
        var record = BuildSyntheticFileRecord("deleted.txt", parentFrn: 5, dataSize: 100, isDirectory: false);
        record[0x16] = 0; // clear the in-use flag
        SealFixups(record);

        var records = new MftScanEngine.MftRecords(10);
        MftScanEngine.ParseRecord(record, 2, records);

        Assert.Equal(0, records.Flags[2]);
        Assert.Null(records.Name[2]);
    }

    // ------------------------------------------------------------------
    // Real-volume integration (requires admin + NTFS; self-skips otherwise.
    // GitHub Actions runners are elevated, so CI exercises these for real.)
    // ------------------------------------------------------------------

    [Fact]
    public async Task MftScan_SystemDrive_CompletesWithPlausibleRecursiveTotals()
    {
        if (!MftScanEngine.IsSupported(@"C:\"))
            return; // not elevated or not NTFS — covered in CI

        var engine = new MftScanEngine();
        var request = new ScanRequest(@"C:\", Array.Empty<string>());
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));

        ScanBatch? final = null;
        await foreach (var batch in engine.ScanAsync(request, cts.Token))
            final = batch;

        Assert.NotNull(final);
        Assert.True(final!.FilesScanned > 10_000, $"implausibly few files: {final.FilesScanned}");
        Assert.True(final.BytesTotal > 1_000_000_000L, $"implausibly few bytes: {final.BytesTotal}");
        Assert.NotEmpty(final.TopFolders);
        Assert.NotEmpty(final.ByExtensionTopN);
        Assert.DoesNotContain(final.TopFolders, f => string.Equals(f.Path, @"C:\", StringComparison.OrdinalIgnoreCase));
        Assert.All(final.TopFolders, f => Assert.True(f.Bytes <= final.BytesTotal));

        // Recursive folder sizes: C:\Windows must appear and carry its whole subtree.
        var windows = final.TopFolders.FirstOrDefault(f => string.Equals(f.Path, @"C:\Windows", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(windows);
        Assert.True(windows!.Bytes > 1_000_000_000L, $"C:\\Windows reported only {windows.Bytes} bytes — sizes are not recursive");
    }

    [Fact]
    public async Task MftScan_Subtree_ResolvesRootAndFiltersToIt()
    {
        if (!MftScanEngine.IsSupported(@"C:\"))
            return; // not elevated or not NTFS — covered in CI

        var engine = new MftScanEngine();
        var request = new ScanRequest(@"C:\Windows", Array.Empty<string>());
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));

        ScanBatch? final = null;
        await foreach (var batch in engine.ScanAsync(request, cts.Token))
            final = batch;

        Assert.NotNull(final);
        Assert.True(final!.FilesScanned > 1_000, $"implausibly few files under C:\\Windows: {final.FilesScanned}");
        Assert.All(final.TopFolders, f =>
            Assert.StartsWith(@"C:\Windows\", f.Path, StringComparison.OrdinalIgnoreCase));
    }

    // ------------------------------------------------------------------
    // Synthetic record construction
    // ------------------------------------------------------------------

    private static byte[] NewRecordHeader()
    {
        var record = new byte[1024];
        "FILE"u8.CopyTo(record);
        WriteU16(record, 0x04, 0x30); // update sequence array offset
        WriteU16(record, 0x06, 3);    // USN + one entry per 512-byte sector
        WriteU16(record, 0x14, 0x40); // first attribute offset
        WriteU16(record, 0x16, 0x1);  // flags: in use
        return record;
    }

    /// <summary>Stamps the update sequence number over each sector tail, saving originals in the USA.</summary>
    private static void SealFixups(byte[] record)
    {
        const int usaOffset = 0x30;
        record[usaOffset] = 0x34; // USN = 0x1234
        record[usaOffset + 1] = 0x12;
        foreach (var (sectorEnd, usaEntry) in new[] { (510, usaOffset + 2), (1022, usaOffset + 4) })
        {
            record[usaEntry] = record[sectorEnd];         // preserve original bytes
            record[usaEntry + 1] = record[sectorEnd + 1];
            record[sectorEnd] = record[usaOffset];        // stamp USN over the tail
            record[sectorEnd + 1] = record[usaOffset + 1];
        }
    }

    private static byte[] BuildSyntheticFileRecord(string fileName, ulong parentFrn, long dataSize, bool isDirectory)
    {
        var record = NewRecordHeader();
        if (isDirectory)
            WriteU16(record, 0x16, 0x3); // in use + directory

        var offset = 0x40;

        // $FILE_NAME (0x30), resident
        var nameBytes = Encoding.Unicode.GetBytes(fileName);
        var valueLength = 0x42 + nameBytes.Length;
        var attrLength = Align8(0x18 + valueLength);
        WriteU32(record, offset, 0x30);
        WriteU32(record, offset + 0x04, (uint)attrLength);
        record[offset + 0x08] = 0;                 // resident
        record[offset + 0x09] = 0;                 // attribute name length
        WriteU32(record, offset + 0x10, (uint)valueLength);
        WriteU16(record, offset + 0x14, 0x18);     // value offset
        var v = offset + 0x18;
        WriteU64(record, v, parentFrn | (0x1UL << 48)); // parent reference with a sequence number (must be masked off)
        record[v + 0x40] = (byte)fileName.Length;
        record[v + 0x41] = 1;                      // Win32 namespace
        nameBytes.CopyTo(record, v + 0x42);
        offset += attrLength;

        if (!isDirectory && dataSize >= 0)
        {
            // Unnamed $DATA (0x80), non-resident with LowestVcn = 0
            WriteU32(record, offset, 0x80);
            WriteU32(record, offset + 0x04, 0x48);
            record[offset + 0x08] = 1;             // non-resident
            record[offset + 0x09] = 0;             // unnamed
            WriteU64(record, offset + 0x10, 0);    // LowestVcn
            WriteU16(record, offset + 0x20, 0x40); // run array offset
            WriteU64(record, offset + 0x30, (ulong)dataSize);
            record[offset + 0x40] = 0;             // empty run list
            offset += 0x48;
        }

        WriteU32(record, offset, 0xFFFFFFFF);      // attribute list terminator
        offset += 8;

        WriteU32(record, 0x18, (uint)offset);      // bytes in use
        SealFixups(record);
        return record;
    }

    private static int Align8(int value) => (value + 7) & ~7;
    private static void WriteU16(byte[] buffer, int offset, ushort value) => BitConverter.GetBytes(value).CopyTo(buffer, offset);
    private static void WriteU32(byte[] buffer, int offset, uint value) => BitConverter.GetBytes(value).CopyTo(buffer, offset);
    private static void WriteU64(byte[] buffer, int offset, ulong value) => BitConverter.GetBytes(value).CopyTo(buffer, offset);
}
