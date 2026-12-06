[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseSingularNouns','',Justification='Internal collection helper names are shared with the existing tool contracts.')]
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions','',Scope='Function',Target='New-GtDirectory',Justification='This helper creates the evidence owner; public cleanup commands govern mutations with Apply.')]
[Diagnostics.CodeAnalysis.SuppressMessageAttribute('PSUseShouldProcessForStateChangingFunctions','',Scope='Function',Target='New-GtInputValidationAudit',Justification='This helper records validation evidence and does not change user data.')]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$script:GameTestRepo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$script:GameTestBuildRoot = Join-Path $script:GameTestRepo 'tools\CustomBuildLocal'
$script:GameTestArtifactRoot = Join-Path $PSScriptRoot 'artifacts'
$script:AssetAuthoringWorkspace = Join-Path $script:GameTestRepo 'tools\asset-authoring\workspace'
. (Join-Path $script:GameTestRepo 'tools\runtime-verification\WindowsDesktop.ps1')
. (Join-Path $script:GameTestRepo 'tools\runtime-verification\EvidencePaths.ps1')
$script:GtValidatedDirectories = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$script:GtStorageReferenceCache = $null

function Get-GtPath([string] $Path) {
    return [IO.Path]::GetFullPath($Path).TrimEnd('\', '/')
}

function Test-GtWithin([string] $Path, [string] $Parent) {
    $a = Get-GtPath $Path; $b = Get-GtPath $Parent
    return $a.Equals($b, [StringComparison]::OrdinalIgnoreCase) -or
        $a.StartsWith($b + '\', [StringComparison]::OrdinalIgnoreCase)
}

function Assert-GtPlainPath([string] $Path) {
    $absolute = [IO.Path]::GetFullPath($Path)
    $root = [IO.Path]::GetPathRoot($absolute)
    $boundary = $root.TrimEnd('\', '/')
    $cursor = $absolute.TrimEnd('\', '/')
    while ($cursor) {
        if ($script:GtValidatedDirectories.Contains($cursor)) { break }
        $atRoot = $cursor.Equals($boundary, [StringComparison]::OrdinalIgnoreCase)
        try {
            $attributes=[IO.File]::GetAttributes($(if ($atRoot) { $root } else { $cursor }))
            if ($attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Reparse points are not accepted: $cursor" }
            if ($attributes -band [IO.FileAttributes]::Directory) { [void]$script:GtValidatedDirectories.Add($cursor) }
        } catch {
            $cause=$_.Exception.InnerException
            if ($cause -isnot [IO.FileNotFoundException] -and $cause -isnot [IO.DirectoryNotFoundException]) { throw }
        }
        if ($atRoot) { break }
        $cursor = [IO.Path]::GetDirectoryName($cursor).TrimEnd('\', '/')
    }
}

function Assert-GtTree([string] $Path) {
    $script:GtValidatedDirectories.Clear()
    Assert-GtPlainPath $Path
    $root=[IO.DirectoryInfo]::new($Path)
    if ($root.Exists) {
        $pending=[Collections.Generic.Stack[IO.DirectoryInfo]]::new()
        $pending.Push($root)
        while ($pending.Count) {
            foreach ($item in $pending.Pop().EnumerateFileSystemInfos()) {
                $attributes=$item.Attributes
                if ($attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Reparse point in tree: $($item.FullName)" }
                if ($attributes -band [IO.FileAttributes]::Directory) {
                    [void]$script:GtValidatedDirectories.Add($item.FullName)
                    $pending.Push([IO.DirectoryInfo]$item)
                }
            }
        }
    }
}

function Assert-GtFile([string] $Path) {
    Assert-GtPlainPath $Path
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "Missing file: $Path" }
}

function Write-GtJson([string] $Path, [object] $Value) {
    Assert-GtPlainPath $Path
    $temporary=$Path + '.tmp-' + [guid]::NewGuid().ToString('N')
    $previous=$Path + '.old-' + [guid]::NewGuid().ToString('N')
    try {
        [IO.File]::WriteAllText($temporary, (ConvertTo-Json -InputObject $Value -Depth 20), [Text.UTF8Encoding]::new($false))
        if (Test-Path -LiteralPath $Path) { [IO.File]::Replace($temporary,$Path,$previous) }
        else { [IO.File]::Move($temporary,$Path) }
    } finally {
        foreach ($ownedFile in @($temporary,$previous)) { if (Test-Path -LiteralPath $ownedFile -PathType Leaf) { Remove-Item -LiteralPath $ownedFile -Force } }
    }
}

function Get-GtHash([string] $Path) { Assert-GtFile $Path; return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash }

function Initialize-GtFileStorage {
    if (-not ('SolastaUB.Tools.FileStorage' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
namespace SolastaUB.Tools {
    public sealed class FileStorage {
        [StructLayout(LayoutKind.Sequential)]
        internal struct FileIdentity {
            public uint Attributes, CreationLow, CreationHigh, AccessLow, AccessHigh,
                WriteLow, WriteHigh, Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;

            public string Key { get { return Volume.ToString("X8") + IndexHigh.ToString("X8") + IndexLow.ToString("X8"); } }
            public long Index { get { return ((long)IndexHigh << 32) | IndexLow; } }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DirectoryEntry {
            public uint NextOffset, Index;
            public long Creation, Access, Write, Change, Length, Allocation;
            public uint Attributes, NameBytes, EaSize;
            public byte ShortNameLength;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 12)]
            public string ShortName;
            public long FileId;
            public char Name;
        }

        private struct FileKey : IEquatable<FileKey> {
            private readonly uint volume;
            private readonly long index;

            public FileKey(uint volume, long index) {
                this.volume = volume;
                this.index = index;
            }

            public bool Equals(FileKey other) { return volume == other.volume && index == other.index; }
            public override bool Equals(object other) { return other is FileKey && Equals((FileKey)other); }
            public override int GetHashCode() { return unchecked((int)volume * 397 ^ index.GetHashCode()); }
        }

        private const int DirectoryBufferSize = 64 * 1024;
        private static readonly int NameOffset = (int)Marshal.OffsetOf(typeof(DirectoryEntry), "Name");
        private static readonly int NameBytesOffset = (int)Marshal.OffsetOf(typeof(DirectoryEntry), "NameBytes");
        private static readonly int AttributesOffset = (int)Marshal.OffsetOf(typeof(DirectoryEntry), "Attributes");
        private static readonly int LengthOffset = (int)Marshal.OffsetOf(typeof(DirectoryEntry), "Length");
        private static readonly int FileIdOffset = (int)Marshal.OffsetOf(typeof(DirectoryEntry), "FileId");

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileIdentity identity);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int informationClass,
            IntPtr buffer, int size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
            IntPtr security, FileMode mode, uint flags, IntPtr template);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern uint GetCompressedFileSizeW(string path, out uint high);
        [DllImport("kernel32.dll")]
        private static extern void SetLastError(uint error);

        internal static FileIdentity Identify(FileStream input) { return Identify(input.SafeFileHandle); }

        private static FileIdentity Identify(SafeFileHandle handle) {
            FileIdentity identity;
            if (!GetFileInformationByHandle(handle, out identity))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            return identity;
        }

        private long unsharedBytes;
        private readonly Dictionary<FileKey, long> files = new Dictionary<FileKey, long>();

        public static FileStorage Measure(string[] roots, string[] excluded) {
            var result = new FileStorage();
            var omissions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in excluded) omissions.Add(Path.GetFullPath(path));
            foreach (var path in roots) {
                var root = Path.GetFullPath(path);
                if (omissions.Contains(root)) continue;
                var attributes = File.GetAttributes(root);
                AssertPlain(root, attributes);
                var volume = Path.GetPathRoot(root);
                if ((attributes & FileAttributes.Directory) != 0 && !volume.StartsWith(@"\\") &&
                    new DriveInfo(volume).DriveFormat == "NTFS")
                    result.MeasureNtfs(root, omissions);
                else
                    result.MeasureByHandle(root, omissions);
            }
            return result;
        }

        private static void AssertPlain(string path, FileAttributes attributes) {
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("A storage path is a reparse point: " + path);
        }

        private void MeasureNtfs(string root, HashSet<string> omissions) {
            const uint listDirectory = 0x0001;
            const uint directoryHandleFlags = 0x02200000; // BACKUP_SEMANTICS | OPEN_REPARSE_POINT
            const int fileIdBothDirectoryInfo = 10;
            const int noMoreFiles = 18;
            var pending = new Stack<string>();
            pending.Push(root);
            var buffer = Marshal.AllocHGlobal(DirectoryBufferSize);
            try {
                while (pending.Count > 0) {
                    var directory = pending.Pop();
                    using (var handle = CreateFileW(LongPath(directory), listDirectory,
                        FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open,
                        directoryHandleFlags, IntPtr.Zero)) {
                        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), directory);
                        var identity = Identify(handle);
                        AssertPlain(directory, (FileAttributes)identity.Attributes);
                        while (GetFileInformationByHandleEx(handle, fileIdBothDirectoryInfo, buffer, DirectoryBufferSize)) {
                            int position = 0;
                            while (true) {
                                var entry = IntPtr.Add(buffer, position);
                                var next = Marshal.ReadInt32(entry);
                                var nameBytes = Marshal.ReadInt32(entry, NameBytesOffset);
                                var limit = next == 0 ? DirectoryBufferSize - position : next;
                                if (nameBytes <= 0 || (nameBytes & 1) != 0 ||
                                    limit > DirectoryBufferSize - position || nameBytes > limit - NameOffset)
                                    throw new IOException("Invalid directory entry: " + directory);
                                var name = Marshal.PtrToStringUni(IntPtr.Add(entry, NameOffset), nameBytes / 2);
                                if (name != "." && name != "..") {
                                    var path = Path.Combine(directory, name);
                                    if (!omissions.Contains(path)) {
                                        var attributes = (FileAttributes)Marshal.ReadInt32(entry, AttributesOffset);
                                        AssertPlain(path, attributes);
                                        if ((attributes & FileAttributes.Directory) != 0)
                                            pending.Push(path);
                                        else
                                            Include(path, attributes, identity.Volume, Marshal.ReadInt64(entry, FileIdOffset),
                                                Marshal.ReadInt64(entry, LengthOffset));
                                    }
                                }
                                if (next == 0) break;
                                position += next;
                            }
                        }
                        var error = Marshal.GetLastWin32Error();
                        if (error != noMoreFiles) throw new Win32Exception(error, directory);
                    }
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        private void MeasureByHandle(string root, HashSet<string> omissions) {
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0) {
                var path = pending.Pop();
                if (omissions.Contains(path)) continue;
                var attributes = File.GetAttributes(path);
                AssertPlain(path, attributes);
                if ((attributes & FileAttributes.Directory) != 0) {
                    foreach (var entry in Directory.EnumerateFileSystemEntries(path)) pending.Push(entry);
                    continue;
                }
                using (var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) {
                    var identity = Identify(stream);
                    Include(path, attributes, identity.Volume, identity.Index,
                        ((long)identity.SizeHigh << 32) | identity.SizeLow);
                }
            }
        }

        private static string LongPath(string path) {
            if (path.StartsWith(@"\\?\")) return path;
            return path.StartsWith(@"\\") ? @"\\?\UNC\" + path.Substring(2) : @"\\?\" + path;
        }

        private void Include(string path, FileAttributes attributes, uint volume, long index, long logicalSize) {
            var key = new FileKey(volume, index);
            if (index != 0 && files.ContainsKey(key)) return;
            long size = logicalSize;
            if ((attributes & (FileAttributes.Compressed | FileAttributes.SparseFile)) != 0) {
                uint high;
                SetLastError(0);
                var low = GetCompressedFileSizeW(LongPath(path), out high);
                var error = Marshal.GetLastWin32Error();
                if (low == uint.MaxValue && error != 0) throw new Win32Exception(error, path);
                size = ((long)high << 32) | low;
            }
            if (index == 0) unsharedBytes += size;
            else files.Add(key, size);
        }

        public sealed class Retained {
            private struct Reference {
                public int Count;
                public long Bytes;
            }

            private readonly Dictionary<FileKey, Reference> references = new Dictionary<FileKey, Reference>();
            public long Bytes { get; private set; }

            public void Add(FileStorage storage) {
                Bytes += storage.unsharedBytes;
                foreach (var file in storage.files) {
                    Reference entry;
                    if (!references.TryGetValue(file.Key, out entry)) {
                        entry.Bytes = file.Value;
                        Bytes += file.Value;
                    }
                    else if (entry.Bytes != file.Value)
                        throw new IOException("A shared storage file changed size during measurement.");
                    entry.Count++;
                    references[file.Key] = entry;
                }
            }

            public void Remove(FileStorage storage) {
                Bytes -= storage.unsharedBytes;
                foreach (var file in storage.files) {
                    var entry = references[file.Key];
                    if (--entry.Count > 0) references[file.Key] = entry;
                    else {
                        references.Remove(file.Key);
                        Bytes -= entry.Bytes;
                    }
                }
            }
        }

        public static long Total(FileStorage[] retained) {
            var total = new Retained();
            foreach (var storage in retained) total.Add(storage);
            return total.Bytes;
        }
    }

    public static class GeneratedPayloadValidator {
        public static void Validate(string[] paths, long[] sizes, long[] ticks, string[] hashes) {
            var checkedFiles = new ConcurrentDictionary<string, Lazy<string>>(StringComparer.Ordinal);
            Parallel.For(0, paths.Length, new ParallelOptions { MaxDegreeOfParallelism = 3 }, i => {
                var file = new FileInfo(paths[i]);
                if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0 ||
                    file.Length != sizes[i] || file.LastWriteTimeUtc.Ticks != ticks[i])
                    throw new IOException("Generated payload changed after planning: " + paths[i]);
                using (var input = new FileStream(paths[i], FileMode.Open, FileAccess.Read,
                    FileShare.Read, 1024 * 1024, FileOptions.SequentialScan)) {
                    var identity = FileStorage.Identify(input);
                    var key = identity.Key + ":" + sizes[i] + ":" + ticks[i];
                    // Hardlink aliases have one file identity. Validate their data once,
                    // while still comparing each declared name, size, time and digest.
                    var observed = checkedFiles.GetOrAdd(key, _ => new Lazy<string>(() => {
                        using (var algorithm = SHA256.Create())
                            return BitConverter.ToString(algorithm.ComputeHash(input)).Replace("-", "");
                    })).Value;
                    file.Refresh();
                    if (!String.Equals(observed, hashes[i], StringComparison.OrdinalIgnoreCase) ||
                        file.Length != sizes[i] || file.LastWriteTimeUtc.Ticks != ticks[i])
                        throw new IOException("Generated payload changed after planning: " + paths[i]);
                }
            });
        }
    }
}
'@
    }
}

function Assert-GtGeneratedPayloadBatch([object[]]$Files) {
    Initialize-GtFileStorage
    [SolastaUB.Tools.GeneratedPayloadValidator]::Validate(
        [string[]]@($Files | ForEach-Object path),[long[]]@($Files | ForEach-Object bytes),
        [long[]]@($Files | ForEach-Object lastWriteUtcTicks),[string[]]@($Files | ForEach-Object sha256))
}

function Clear-GtRestoredBackup([string] $RunDirectory, [switch] $Preview) {
    $run = Get-GtPath $RunDirectory
    if ($run -eq (Get-GtPath $script:GameTestArtifactRoot) -or -not (Test-GtWithin $run $script:GameTestArtifactRoot)) {
        throw 'Backup cleanup requires an owned run under tools/game-test/artifacts.'
    }
    $transaction = Read-GtObject (Join-Path $run 'Transaction.json')
    if ($transaction.schemaVersion -ne 1 -or $transaction.state -ne 'restored') {
        throw 'Unrestored transactions must retain their backups.'
    }
    $markerPath = Join-Path $transaction.gameDirectory 'Mods\.UBGameTestTransaction.json'
    if (Test-Path -LiteralPath $markerPath) {
        throw 'An unresolved recovery transaction for this game must retain its backups.'
    }
    $backup = Join-Path $run 'Backup'
    $receiptPath = Join-Path $run 'BackupRelease.json'
    if (-not (Test-Path -LiteralPath $backup)) {
        if (Test-Path -LiteralPath $receiptPath) { return Read-GtObject $receiptPath }
        return [pscustomobject]@{ files=0; bytes=0; released=$true }
    }
    Assert-GtTree $backup
    $expected = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in $transaction.files) {
        if (-not $entry.existed) { continue }
        if ($entry.backup -notmatch '^Backup/\d{6}\.bin$') { throw 'Unexpected backup entry in restored transaction.' }
        [void]$expected.Add((Get-GtPath (Join-Path $run $entry.backup)))
    }
    $files = @(Get-ChildItem -LiteralPath $backup -File -Recurse -Force)
    if (@($files | Where-Object { -not $expected.Contains($_.FullName) }).Count) {
        throw 'Unrecognized files in a restored backup were retained.'
    }
    $receipt = [ordered]@{ schemaVersion=1; released=$false; files=$files.Count; bytes=[long]($files | Measure-Object Length -Sum | ForEach-Object { $_.Sum }); utc=[datetime]::UtcNow.ToString('O') }
    if ($Preview) { return [pscustomobject]$receipt }
    Write-GtJson $receiptPath $receipt
    # The fixed child path was checked for traversal and reparse points before removal.
    Remove-Item -LiteralPath $backup -Recurse -Force
    $receipt.released=$true
    Write-GtJson $receiptPath $receipt
    return [pscustomobject]$receipt
}

function New-GtDirectory([string] $Root, [string] $Name) {
    $rootPath = Get-GtPath $Root
    if (-not (Test-GtWithin $rootPath $script:GameTestArtifactRoot)) {
        throw 'EvidenceRoot must be tools/game-test/artifacts or one of its subdirectories.'
    }
    $plan = Get-VerificationEvidencePath -Root $rootPath -Name $Name -ArtifactRoot $script:GameTestArtifactRoot -Layout GameTest
    $path = $plan.directory
    Assert-GtPlainPath $rootPath
    New-Item -ItemType Directory -Path $path | Out-Null
    Write-GtJson (Join-Path $path 'Directory.json') $plan
    return $path
}

function ConvertTo-GtUtcDate([object] $Value) {
    if ($Value -is [datetime]) { return $Value.ToUniversalTime() }
    return [datetime]::Parse([string]$Value,[Globalization.CultureInfo]::InvariantCulture,
        [Globalization.DateTimeStyles]::RoundtripKind).ToUniversalTime()
}

function Resolve-GtArtifactPath([string] $Path) {
    $resolved=Get-GtPath $Path
    $mappingPath=Join-Path $script:GameTestArtifactRoot 'Migration.json'
    if (Test-Path -LiteralPath $mappingPath -PathType Leaf) {
        $migration=Read-GtObject $mappingPath
        if ($migration.schemaVersion -ne 1) { throw 'Unknown artifact migration schema.' }
        foreach ($mapping in @($migration.mappings | Sort-Object { $_.originalRoot.Length } -Descending)) {
            $original=Get-GtPath $mapping.originalRoot
            $current=Get-GtPath $mapping.currentRoot
            if (-not (Test-GtWithin $current $script:GameTestArtifactRoot)) { throw 'Migration destinations must remain within game-test/artifacts.' }
            if (Test-GtWithin $resolved $original) {
                $resolved=$current + $resolved.Substring($original.Length)
                break
            }
        }
    }
    return $resolved
}

function Assert-GtGameStopped {
    Assert-VerificationGameStopped
}

function Get-GtAssemblyCaches([string] $Directory, [string] $AssemblyName) {
    Assert-GtTree $Directory
    $pattern='^' + [regex]::Escape($AssemblyName) + '\.([0-9]{1,5})\.cache(?:\.pdb)?$'
    return @(Get-ChildItem -LiteralPath $Directory -File | Where-Object {
        $_.Name -cmatch $pattern -and [int]$Matches[1] -le [uint16]::MaxValue
    })
}

function Enter-GtLock {
    $mutex=[Threading.Mutex]::new($false,'Local\SolastaUBGameTest')
    try { $acquired=$mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $acquired=$true }
    if (-not $acquired) { $mutex.Dispose(); throw 'Another build or game-test operation owns the deployment lock.' }
    return $mutex
}

function Invoke-GtGit([string[]] $Arguments) {
    $result = @(& git -c ('safe.directory=' + $script:GameTestRepo.Replace('\','/')) -c core.quotepath=false -C $script:GameTestRepo @Arguments)
    if ($LASTEXITCODE -ne 0) { throw "Git failed: $($Arguments -join ' ')" }
    return $result
}

function Assert-GtSelfContainedModelPacks($Distribution) {
    if ($Distribution.schemaVersion -ne 1) { throw 'Unsupported character model archive index.' }
    $archives = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $declared = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $packed = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($file in $Distribution.files) {
        if (-not $declared.Add([string]$file.file)) { throw 'Duplicate character model declaration.' }
    }
    foreach ($pack in $Distribution.packs) {
        if ($pack.PSObject.Properties['sourceVersion']) {
            throw 'Package every character model archive in the current release.'
        }
        if ($pack.file -cnotmatch '^CharacterModels-[0-9]{2}\.zip$' -or -not $archives.Add([string]$pack.file)) {
            throw 'Invalid or duplicate character model archive.'
        }
        foreach ($name in $pack.files) {
            if (-not $packed.Add([string]$name)) { throw 'A character model is assigned to multiple archives.' }
        }
    }
    if (-not $declared.Count -or -not $archives.Count -or -not $packed.SetEquals($declared)) {
        throw 'The current release does not cover all declared character model files.'
    }
}

function Assert-GtStagedModelDistribution([string]$BaseCommit) {
    $comparison = @(if ($BaseCommit) { $BaseCommit })
    $changes = @(Invoke-GtGit (@('diff','--cached','--name-only') + $comparison + '--'))
    $inputs = @(Invoke-GtGit (@('diff','--cached','--name-only','--diff-filter=ACMRT') +
        $comparison + @('--','SolastaUnfinishedBusiness/')))
    Assert-GtModelDistributionChange $changes -PackageInputs $inputs -Staged
}

function Assert-GtModelDistributionChange(
    [string[]]$ChangedPaths, [string]$PublishedCommit, [string[]]$PackageInputs, [switch]$RequirePublishedCommit,
    [switch]$Staged
) {
    . (Join-Path $script:GameTestBuildRoot 'internal/PackagedBlenderModels.ps1')
    $distribution = 'SolastaUnfinishedBusiness/BlenderModels/CharacterModels'
    $catalog = "$distribution/CharacterModels.manifest.json"
    $packs = "$distribution/CharacterModels.packs.json"
    $catalogChanged = $catalog -in $ChangedPaths
    $packsChanged = $packs -in $ChangedPaths
    $projectPrefix = 'SolastaUnfinishedBusiness/'
    $projectInputs = @($PackageInputs | Where-Object { $_ -and $_.StartsWith($projectPrefix, [StringComparison]::Ordinal) } |
        ForEach-Object { $_.Substring($projectPrefix.Length) })
    Assert-PackagedBlenderModel $projectInputs @(Get-PackagedBlenderModelPath (Join-Path $script:GameTestRepo 'SolastaUnfinishedBusiness')) -Partial
    $appearanceChanged = $ChangedPaths | Where-Object {
        $_ -match '^tools/blender-models/Character[^/]+/(?!resource-package\.json$).+\.(?:json|blend|fbx|shader|cginc)$'
    }

    if ($catalogChanged -or $packsChanged -or $appearanceChanged) {
        if (-not ($catalogChanged -and $packsChanged)) {
            throw 'Include both CharacterModels.manifest.json and CharacterModels.packs.json from the same game-verified model release.'
        }
        if ($RequirePublishedCommit -and -not $PublishedCommit) {
            throw 'The working tree contains character model changes awaiting a game-verified, published release.'
        }
    }
    if ($packsChanged -and ($PublishedCommit -or $Staged)) {
        $distributionFile = (Invoke-GtGit @('show', "${PublishedCommit}:$packs")) -join "`n" | ConvertFrom-Json
        Assert-GtSelfContainedModelPacks $distributionFile
        $configurationPath = "${PublishedCommit}:tools/blender-models/CharacterFaces/resource-package.json"
        $configuration = (Invoke-GtGit @('show', $configurationPath)) -join "`n" | ConvertFrom-Json
        $tag = $configuration.tagName.Replace('{version}', [string]$distributionFile.version)
        if ($tag -cnotmatch '^[A-Za-z0-9_.-]+$' -or $distributionFile.baseUrl -cne $configuration.downloadBaseUrl.Replace('{tag}', $tag)) {
            throw 'The character model distribution has an invalid release location.'
        }
    }
    if ($packsChanged -and $PublishedCommit) {
        $receiptPath = Join-Path $script:AssetAuthoringWorkspace "ModelReleaseReceipts/$tag.json"
        if (-not (Test-Path -LiteralPath $receiptPath -PathType Leaf)) {
            throw "Publish and verify the model release referenced by this branch: $tag."
        }
        $receipt = Read-GtObject $receiptPath
        if ($receipt.status -cne 'PASS_PUBLISHED_MODEL_RESOURCES' -or $receipt.tag -cne $tag -or
            $receipt.catalogSha256 -cne $distributionFile.catalogSha256) {
            throw 'The release receipt does not identify the model distribution in this push.'
        }
        foreach ($path in $catalog, $packs) {
            $name = [IO.Path]::GetFileName($path)
            if ($receipt.metadataBlobs.$name -cne [string](Invoke-GtGit @('rev-parse', "${PublishedCommit}:$path"))) {
                throw "The published model metadata differs from the distribution commit: $name"
            }
        }
    }
}

function Get-GtSourceIdentity([string] $TargetCommit = 'HEAD') {
    $headCommit = [string](Invoke-GtGit @('rev-parse','--verify','HEAD^{commit}'))
    $target = [string](Invoke-GtGit @('rev-parse','--verify', ($TargetCommit + '^{commit}')))
    if ($target -ne $headCommit) { throw 'The wrapper builds HEAD plus the working tree. TargetCommit must resolve to the current HEAD.' }
    $files = @()
    $sourcePaths=@('--','.',':(exclude)tools')
    $overlay = @(Invoke-GtGit (@('diff','HEAD','--name-only','--diff-filter=ACDMRTUXB') + $sourcePaths))
    $overlay += @(Invoke-GtGit @('ls-files','--others','--exclude-standard'))
    $overlay += @('SolastaUnfinishedBusiness/Assembly-CSharp.dll','lib/Assembly-CSharp_public.dll')
    $overlayPaths=[Collections.Generic.SortedSet[string]]::new([StringComparer]::Ordinal)
    foreach ($relative in $overlay) {
        if ($relative -notmatch '^tools/') { [void]$overlayPaths.Add($relative) }
    }
    foreach ($relative in $overlayPaths) {
        $path = Join-Path $script:GameTestRepo $relative
        if (Test-Path -LiteralPath $path -PathType Leaf) {
            $files += [ordered]@{ path = $relative; sha256 = Get-GtHash $path }
        } else { $files += [ordered]@{ path = $relative; sha256 = $null } }
    }
    $state = [ordered]@{
        head = $headCommit; targetCommit = $target
        branch = [string](Invoke-GtGit @('branch','--show-current'))
        status = @(Invoke-GtGit (@('status','--porcelain=v1') + $sourcePaths))
        index = @(Invoke-GtGit (@('diff','--cached','--raw','--full-index') + $sourcePaths)); overlayFiles = $files
    }
    $jsonArguments=@{Depth=10;Compress=$true}
    if ((Get-Command ConvertTo-Json).Parameters.ContainsKey('EscapeHandling')) {
        # Match Windows PowerShell's JSON escaping on PowerShell 7 as well.
        $jsonArguments.EscapeHandling='EscapeHtml'
    }
    $bytes = [Text.Encoding]::UTF8.GetBytes(($state | ConvertTo-Json @jsonArguments))
    $algorithm = [Security.Cryptography.SHA256]::Create()
    try { $digest = [BitConverter]::ToString($algorithm.ComputeHash($bytes)).Replace('-','') } finally { $algorithm.Dispose() }
    return [ordered]@{ digest = $digest; state = $state }
}

function Test-GtSourceContent($Expected, $Actual) {
    # Staging changes the audit snapshot, not the bytes consumed by the build.
    # Retain the complete snapshot while comparing its source content for reuse.
    try {
        foreach ($name in @('head','targetCommit','branch')) {
            if ($Expected.state.$name -cne $Actual.state.$name) { return $false }
        }
        if (-not $Expected.state.head -or -not $Expected.state.targetCommit) { return $false }
        $tables=[Collections.Generic.List[object]]::new()
        foreach ($identity in @($Expected,$Actual)) {
            $table=[Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
            foreach ($entry in $identity.state.overlayFiles) {
                if ([string]::IsNullOrWhiteSpace($entry.path) -or $table.ContainsKey($entry.path) -or
                    ($null -ne $entry.sha256 -and $entry.sha256 -notmatch '^[A-Fa-f0-9]{64}$')) { return $false }
                $table.Add($entry.path,$entry.sha256)
            }
            $tables.Add($table)
        }
        if ($tables[0].Count -ne $tables[1].Count) { return $false }
        foreach ($path in $tables[0].Keys) {
            if (-not $tables[1].ContainsKey($path) -or $tables[0][$path] -ine $tables[1][$path]) { return $false }
        }
        return $true
    } catch { return $false }
}

function Get-GtManifest([string] $Directory) {
    Assert-GtTree $Directory
    $root = Get-GtPath $Directory
    [string[]]$paths = @(Get-ChildItem -LiteralPath $root -Recurse -File -Force | ForEach-Object FullName)
    [Array]::Sort($paths, [StringComparer]::Ordinal)
    return @($paths | ForEach-Object {
        [ordered]@{ path = $_.Substring($root.Length + 1).Replace('\','/'); size = (Get-Item -LiteralPath $_).Length; sha256 = Get-GtHash $_ }
    })
}

function Get-GtManifestMismatch([string] $Directory, [object[]] $Manifest) {
    $actual = @(Get-GtManifest $Directory)
    if ($actual.Count -ne $Manifest.Count) { return "Manifest file count differs: $Directory" }
    $expectedByPath = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
    foreach ($entry in $Manifest) {
        if ($expectedByPath.ContainsKey($entry.path)) { throw "Duplicate manifest path: $($entry.path)" }
        $expectedByPath.Add($entry.path, $entry)
    }
    foreach ($entry in $actual) {
        if (-not $expectedByPath.ContainsKey($entry.path) -or
            $entry.sha256 -ne $expectedByPath[$entry.path].sha256 -or
            $entry.size -ne $expectedByPath[$entry.path].size) {
            return "Manifest mismatch: $($entry.path)"
        }
    }
}

function Assert-GtManifest([string] $Directory, [object[]] $Manifest) {
    $mismatch = Get-GtManifestMismatch $Directory $Manifest
    if ($mismatch) { throw $mismatch }
}

function Test-GtBuildPayload($Build, [string]$BuildDirectory, [string]$FormalOutput, [string]$Archive) {
    if (-not [IO.File]::Exists($Archive) -or (Get-GtHash $Archive) -ine $Build.zipSha256) { return $false }
    $stage = Get-GtPath (Join-Path $BuildDirectory $Build.stage)
    if ($stage -eq $BuildDirectory -or -not (Test-GtWithin $stage $BuildDirectory)) { throw 'Invalid staging path.' }
    foreach ($directory in @($stage, $FormalOutput)) {
        if (-not [IO.Directory]::Exists($directory)) { return $false }
        # Path and IO errors remain actionable. Only a retired or mismatched payload is a cache miss.
        if (Get-GtManifestMismatch $directory @($Build.manifest)) { return $false }
    }
    return $true
}

function Get-GtCompletedBuild([IO.DirectoryInfo] $Directory) {
    Assert-GtPlainPath $directory.FullName
    if ($directory.Name -cmatch '^r-[a-f0-9]{16}$') {
        $ownerPath = Join-Path $directory.FullName 'Directory.json'
        if (-not [IO.File]::Exists($ownerPath)) { return }
        try {
            $owner = Read-GtObject $ownerPath
            if ($owner.schemaVersion -ne 1 -or $owner.layout -cne 'GameTest' -or
                $owner.requestedName -cne 'Build' -or
                (Get-GtPath $owner.directory) -ne (Get-GtPath $directory.FullName)) { return }
        } catch { return }
    } elseif ($directory.Name -cnotmatch '^\d{8}-\d{6}-\d{3}-Build-[a-f0-9]{8}$') { return }
    $receiptPath = Join-Path $directory.FullName 'Build.json'
    if (-not [IO.File]::Exists($receiptPath)) { return }
    try {
        $receipt = Read-GtObject $receiptPath
        if ($receipt.schemaVersion -ne 1 -or $receipt.status -cne 'PASS' -or
            $receipt.stage -cne 'Stage/SolastaUnfinishedBusiness') { return }
        if ($null -eq $receipt.manifest) { throw 'Incomplete build manifest.' }
        foreach ($entry in $receipt.manifest) {
            if ($null -eq $entry.path -or $null -eq $entry.size -or $null -eq $entry.sha256) { throw 'Incomplete build manifest entry.' }
        }
        [pscustomobject]@{path=$directory.FullName;receipt=$receipt;receiptPath=$receiptPath;
            hash=Get-GtHash $receiptPath;completed=ConvertTo-GtUtcDate $receipt.completedUtc;error=$null}
    } catch {
        [pscustomobject]@{path=$directory.FullName;receipt=$null;receiptPath=$receiptPath;
            hash=$null;completed=[datetime]::MinValue;error=$_.Exception.Message}
    }
}

function Get-GtCompletedBuilds([string] $Parent, [string] $Exclude) {
    foreach ($directory in Get-ChildItem -LiteralPath $Parent -Directory) {
        if ($directory.FullName -eq $Exclude) { continue }
        Get-GtCompletedBuild $directory
    }
}

function Get-GtLastCompletedBuild([string] $Path, [string] $BuildDirectory, [datetime] $StartedUtc) {
    if (-not [IO.File]::Exists($path)) { return }
    try {
        $record = Read-GtObject $path
        if ($record.schemaVersion -ne 1 -or $record.receiptSha256 -cnotmatch '^[A-Fa-f0-9]{64}$' -or
            -not [IO.Path]::IsPathRooted($record.directory)) { return }
        $directory = Get-GtPath $record.directory
        if ($directory -eq $BuildDirectory -or -not (Test-GtWithin $directory $script:GameTestArtifactRoot)) { return }
        $build = Get-GtCompletedBuild ([IO.DirectoryInfo]::new($directory))
        if ($build -and -not $build.error -and $build.hash -eq $record.receiptSha256 -and
            $build.completed -le $StartedUtc.ToUniversalTime()) { $build }
    } catch {
        Write-Verbose ('The last completed build could not supply staging files. ' + $_.Exception.Message)
    }
}

function Copy-GtBuildStage([string] $Source, [string] $BuildDirectory, [object[]] $Manifest, [datetime] $StartedUtc,
    [string] $PreviousBuildIndex = (Join-Path $script:GameTestArtifactRoot 'LastCompletedBuild.json')) {
    $build = Get-GtPath $BuildDirectory
    if (-not (Test-GtWithin $build $script:GameTestArtifactRoot)) { throw 'Build staging must remain within the artifact root.' }
    Assert-GtPlainPath $build; Assert-GtPlainPath $Source
    $stage = Join-Path $build 'Stage/SolastaUnfinishedBusiness'
    if (Test-Path -LiteralPath $stage) { throw 'Build staging requires a new Stage directory.' }
    $previousStage = $null
    $previousByPath = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::Ordinal)
    # A completed build owns reusable bytes across evidence roots.
    $siblings = @(Get-GtCompletedBuilds (Split-Path -Parent $build) -Exclude $build)
    # A damaged optional receipt cannot authorize borrowing older payloads.
    $previous = $null
    if (-not @($siblings | Where-Object error).Count) {
        $previous = $siblings | Where-Object {$_.completed -le $StartedUtc.ToUniversalTime()} |
            Sort-Object completed -Descending | Select-Object -First 1
        $lastCompleted = Get-GtLastCompletedBuild $PreviousBuildIndex $build $StartedUtc
        if ($lastCompleted -and (-not $previous -or $lastCompleted.completed -gt $previous.completed)) {
            $previous = $lastCompleted
        }
    }
    if ($previous) {
        $prior = $previous.receipt
        $previousStage = Join-Path $previous.path $prior.stage
        Assert-GtPlainPath $previousStage
        foreach ($entry in $prior.manifest) {
            if ($previousByPath.ContainsKey($entry.path)) { throw "Duplicate previous build manifest path: $($entry.path)" }
            $previousByPath.Add($entry.path, $entry)
        }
    }
    $linked = 0; $copied = 0; $linkedBytes = 0L
    foreach ($entry in $Manifest) {
        $sourceFile = Join-Path $Source $entry.path
        $destination = Join-Path $stage $entry.path
        if (-not (Test-GtWithin $sourceFile $Source) -or -not (Test-GtWithin $destination $stage)) { throw 'Build manifest path escapes staging.' }
        if ($entry.sha256 -notmatch '^[A-Fa-f0-9]{64}$') { throw 'Build manifest requires SHA-256 digests.' }
        Assert-GtFile $sourceFile; Assert-GtPlainPath $destination
        $usePrevious = $false
        if ($previousStage -and $previousByPath.ContainsKey($entry.path)) {
            $priorEntry = $previousByPath[$entry.path]
            if ($priorEntry.size -eq $entry.size -and $priorEntry.sha256 -eq $entry.sha256) {
                $previousFile = Join-Path $previousStage $entry.path
                if (-not (Test-GtWithin $previousFile $previousStage)) { throw 'Build manifest path escapes previous staging.' }
                Assert-GtPlainPath $previousFile
                if (Test-Path -LiteralPath $previousFile -PathType Leaf) {
                    $priorFile = Get-Item -LiteralPath $previousFile -Force
                    $currentFile = Get-Item -LiteralPath $sourceFile -Force
                    # ReadOnly is an intentional Stage protection, not part of the live output's metadata.
                    $attributeMask = -bnot [int][IO.FileAttributes]::ReadOnly
                    $usePrevious = $priorFile.Length -eq $entry.size -and $currentFile.Length -eq $entry.size -and
                        $priorFile.LastWriteTimeUtc.Ticks -eq $currentFile.LastWriteTimeUtc.Ticks -and
                        (([int]$priorFile.Attributes -band $attributeMask) -eq ([int]$currentFile.Attributes -band $attributeMask))
                    if ($usePrevious) { $usePrevious = (Get-GtHash $previousFile) -eq $entry.sha256 }
                    if ($usePrevious -and (Get-GtHash $sourceFile) -ne $entry.sha256) { throw "Build output changed before staging: $($entry.path)" }
                }
            }
        }
        if ($usePrevious) {
            if (Test-Path -LiteralPath $destination) { throw "Staging destination already exists: $destination" }
            New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force | Out-Null
            try { New-Item -ItemType HardLink -Path ('\\?\'+$destination) -Target ('\\?\'+$previousFile) -ErrorAction Stop | Out-Null }
            catch {
                # A partial creation is not overwritten: doing so could write through the borrowed inode.
                if (Test-Path -LiteralPath $destination) { throw "Hard-link creation left an unexpected staging entry: $destination. $($_.Exception.Message)" }
                Copy-GtFile $sourceFile $destination -ExpectedSha256 $entry.sha256
                $copied++
                continue
            }
            if ((Get-GtHash $destination) -ne $entry.sha256) { throw "Linked staging verification failed: $destination" }
            $linked++
            $linkedBytes += $entry.size
        } else {
            Copy-GtFile $sourceFile $destination -ExpectedSha256 $entry.sha256
            $copied++
        }
    }
    Write-Verbose "Build staging reused $linked previous-Stage files and independently copied $copied files."
    [ordered]@{sourceBuild=$(if ($previous) { $previous.path });linkedFiles=$linked;linkedBytes=$linkedBytes;copiedFiles=$copied}
}

function Copy-GtFile([string] $Source, [string] $Destination, [string] $ExpectedSha256, [switch] $SkipIfIdentical) {
    Assert-GtFile $Source; Assert-GtPlainPath $Destination
    if ($ExpectedSha256 -and $ExpectedSha256 -notmatch '^[A-Fa-f0-9]{64}$') { throw 'ExpectedSha256 must be a SHA-256 digest.' }
    if ($SkipIfIdentical -and -not $ExpectedSha256) { throw 'SkipIfIdentical requires an independently verified ExpectedSha256.' }
    if ($SkipIfIdentical -and (Test-Path -LiteralPath $Destination -PathType Leaf) -and (Get-GtHash $Destination) -eq $ExpectedSha256) { return }
    New-Item -ItemType Directory -Path (Split-Path -Parent $Destination) -Force | Out-Null
    Copy-Item -LiteralPath $Source -Destination $Destination -Force
    $expected=if ($ExpectedSha256) { $ExpectedSha256 } else { Get-GtHash $Source }
    if ($expected -ne (Get-GtHash $Destination)) { throw "Copy verification failed: $Destination" }
}

function Copy-GtProbeReference([string] $Source, [string] $Destination, [string] $ExpectedSha256) {
    if (-not (Test-GtWithin $Destination $script:GameTestArtifactRoot) -or
        [IO.Path]::GetExtension($Source) -ine '.dll') {
        Copy-GtFile $Source $Destination -ExpectedSha256 $ExpectedSha256
        return
    }
    Assert-GtFile $Source
    Assert-GtPlainPath $Destination
    if ($ExpectedSha256 -notmatch '^[A-Fa-f0-9]{64}$') { throw 'A probe reference requires a SHA-256 digest.' }
    $retained = Join-Path $script:GameTestArtifactRoot ('.reference-assemblies/{0}.dll' -f $ExpectedSha256.ToLowerInvariant())
    Assert-GtPlainPath $retained
    if (-not (Test-Path -LiteralPath $retained -PathType Leaf)) {
        $pending = $retained + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
        try {
            Copy-GtFile $Source $pending -ExpectedSha256 $ExpectedSha256
            [IO.File]::Move($pending, $retained)
        } finally {
            if ([IO.File]::Exists($pending)) { [IO.File]::Delete($pending) }
        }
    }
    if ((Get-GtHash $retained) -ne $ExpectedSha256) { throw "Stored probe reference changed: $retained" }
    if (Test-Path -LiteralPath $Destination) { throw "Probe reference archive already exists: $Destination" }
    New-Item -ItemType Directory -Path (Split-Path -Parent $Destination) -Force | Out-Null
    try {
        New-Item -ItemType HardLink -Path ('\\?\' + $Destination) -Target ('\\?\' + $retained) -ErrorAction Stop | Out-Null
    } catch {
        if (Test-Path -LiteralPath $Destination) { throw }
        Copy-GtFile $Source $Destination -ExpectedSha256 $ExpectedSha256
        return
    }
    if ((Get-GtHash $Destination) -ne $ExpectedSha256) { throw "Linked probe reference verification failed: $Destination" }
}

function Clear-GtSupersededBuildAssets {
    [CmdletBinding(SupportsShouldProcess=$true)]
    param(
        [Parameter(Mandatory=$true)][string]$BuildDirectory,
        [string[]]$ReferencePath=@(),
        [ValidateRange(2,100)][int]$KeepLatest=2
    )
    $current=Get-GtPath $BuildDirectory
    if(-not(Test-GtWithin $current $script:GameTestArtifactRoot)){throw 'Build asset retention is limited to artifact builds.'}
    $parent=Split-Path -Parent $current
    $report=[ordered]@{schemaVersion=1;status='NOT_RUN';releasedFiles=0;releasedLogicalBytes=0L;retained=@();released=@()}
    $game=Get-VerificationProcessState -Name Solasta
    if(-not $game.querySucceeded -or $game.matches.Count){$report.status='RETAINED_GAME_NOT_STOPPED';return $report}
    $lock=Enter-GtLock
    try {
        Assert-GtPlainPath $current;Assert-GtTree $parent
        $references=Read-GtStorageReferences $ReferencePath
        $records=@(Get-GtCompletedBuilds $parent)
        foreach($invalid in @($records|Where-Object error)){$report.retained+=@{path=$invalid.path;reason='unrecognized-build-receipt'}}
        $builds=@($records|Where-Object {-not $_.error})
        $newest=@($builds|Sort-Object completed -Descending|Select-Object -First $KeepLatest|ForEach-Object path)
        foreach($build in $builds){
            if($build.path -eq $current -or $build.path -in $newest){$report.retained+=@{path=$build.path;reason='current-or-latest-build'};continue}
            $modelRoot=Get-GtPath (Join-Path $build.path 'Stage/SolastaUnfinishedBusiness/BlenderModels')
            if(-not(Test-GtWithin $modelRoot $build.path)){throw 'A build model root escaped its build.'}
            if(Test-GtStorageReferenceOverlap $build.path $references){
                $report.retained+=@{path=$build.path;reason='declared-input-reference'}
                continue
            }
            $markerPath=Join-Path $build.path 'BuildAssetRelease.json'
            try {
                $entries=@($build.receipt.manifest|Where-Object {$_.path.StartsWith('BlenderModels/',[StringComparison]::Ordinal)})
                if(-not $entries.Count){continue}
                $prior=$null
                if([IO.File]::Exists($markerPath)){
                    $prior=Read-GtObject $markerPath
                    if($prior.schemaVersion -ne 1 -or $prior.originalBuildReceiptSha256 -ine $build.hash){throw 'A build release marker has another owner.'}
                    if($prior.completed){continue}
                }
                Assert-GtTree $modelRoot
                $expected=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
                $files=@(foreach($entry in $entries){
                    $path=Get-GtPath (Join-Path (Join-Path $build.path $build.receipt.stage) $entry.path)
                    if(-not(Test-GtWithin $path $modelRoot)-or -not $expected.Add($path)-or $entry.sha256 -cnotmatch '^[a-fA-F0-9]{64}$'){throw 'Invalid staged model manifest ownership.'}
                    if(-not[IO.File]::Exists($path)){if($null -eq $prior){throw 'A staged model payload is missing.'};continue}
                    Assert-GtFile $path
                    $item=Get-Item -LiteralPath $path -Force
                    if($item.Length -ne $entry.size -or (Get-GtHash $path)-ine $entry.sha256){throw 'A staged model payload changed.'}
                    [pscustomobject]@{path=$path;size=$item.Length;ticks=$item.LastWriteTimeUtc.Ticks}
                })
                foreach($file in Get-ChildItem -LiteralPath $modelRoot -File -Recurse -Force){if(-not $expected.Contains($file.FullName)){throw 'An unowned file exists in the staged model directory.'}}
                Assert-GtStorageReferences $references
                if((Get-GtHash $build.receiptPath)-ine $build.hash){throw 'A build receipt changed during release validation.'}
                $game=Get-VerificationProcessState -Name Solasta
                if(-not $game.querySucceeded -or $game.matches.Count){throw 'The game must remain stopped during build asset release.'}
                if(-not $PSCmdlet.ShouldProcess($modelRoot,'Release superseded staged model assets')){continue}
                $marker=[ordered]@{schemaVersion=1;completed=$false;originalBuildReceiptSha256=$build.hash;files=$entries.Count;metadataAndDllsPreserved=$true;startedUtc=[datetime]::UtcNow.ToString('o')}
                Write-GtJson $markerPath $marker
                foreach($file in $files){
                    Assert-GtPlainPath $file.path
                    $item=Get-Item -LiteralPath $file.path -Force
                    if($item.Length -ne $file.size -or $item.LastWriteTimeUtc.Ticks -ne $file.ticks){throw 'A staged model file changed before release.'}
                    Remove-Item -LiteralPath $file.path -Force
                    $report.releasedFiles++;$report.releasedLogicalBytes+=$file.size
                }
                $marker.completed=$true;$marker['completedUtc']=[datetime]::UtcNow.ToString('o');Write-GtJson $markerPath $marker
                $report.released+=@{path=$build.path;files=$files.Count}
            } catch {$report.retained+=@{path=$build.path;reason=$_.Exception.Message}}
        }
        $report.status='COMPLETED';return $report
    } finally {$lock.ReleaseMutex();$lock.Dispose()}
}

function Read-GtObject([string] $Path) { Assert-GtFile $Path; $value=[IO.File]::ReadAllText($Path) | ConvertFrom-Json; return $value }

function Assert-GtRequiredEvidence([string]$Directory, [object]$Requirements) {
    Assert-GtProperties $Requirements @('reportFile','checks') @('reportFile','checks')
    $name = [string]$Requirements.reportFile
    if (-not $name -or [IO.Path]::GetFileName($name) -cne $name -or [IO.Path]::GetExtension($name) -ine '.json' -or
        $name.IndexOfAny([IO.Path]::GetInvalidFileNameChars()) -ge 0) { throw 'Evidence report must be a JSON filename.' }
    Assert-GtTree $Directory
    $reports = @(Get-ChildItem -LiteralPath $Directory -Recurse -File | Where-Object Name -CEQ $name)
    if ($reports.Count -ne 1) { throw "Required evidence report must occur exactly once: $name" }
    $report = Read-GtObject $reports[0].FullName
    Assert-GtProperties $report @('checks') @('checks')
    foreach ($check in @($report.checks)) {
        Assert-GtProperties $check @('name','passed') @('name','passed')
        if ($check.passed -isnot [bool] -or -not $check.passed) { throw "Evidence check failed: $($check.name)" }
    }
    if (@($Requirements.checks).Count -eq 0) { throw 'Required evidence checks are empty.' }
    foreach ($required in @($Requirements.checks)) {
        Assert-GtProperties $required @('name','minimumCount') @('name','minimumCount')
        if (-not $required.name -or $required.minimumCount -isnot [int] -or $required.minimumCount -lt 1) {
            throw 'Each required evidence check needs a name and positive integer count.'
        }
        $matching = @($report.checks | Where-Object name -CEQ $required.name)
        if ($matching.Count -lt $required.minimumCount) { throw "Required evidence check is missing: $($required.name)" }
    }
}

function Assert-GtProperties([object] $Object, [string[]] $Allowed, [string[]] $Required) {
    $properties=@($Object.PSObject.Properties | ForEach-Object { $_.Name })
    foreach ($property in $properties) { if ($property -notin $Allowed) { throw "Unknown JSON property: $property" } }
    foreach ($property in $Required) { if ($property -notin $properties) { throw "Missing JSON property: $property" } }
}

function Get-GtAdapter(
    [string] $Name,
    [string[]] $ScenarioSource=@(),
    [string] $ScenarioType,
    [string] $ScenarioValidator,
    [Nullable[bool]] $ScenarioObservation=$null,
    [Nullable[bool]] $ScenarioSaveScenario=$null,
    [string[]] $ScenarioReferencePath=@()
) {
    $builtIn=@('startup','save-smoke')
    $localRequested=@($ScenarioSource).Count -gt 0 -or $ScenarioType -or $ScenarioValidator -or $null -ne $ScenarioObservation -or $null -ne $ScenarioSaveScenario -or @($ScenarioReferencePath).Count -gt 0
    if ($localRequested) {
        if ($Name -in $builtIn) { throw 'Local scenario arguments cannot override a built-in adapter.' }
        if ($Name -notmatch '^[a-zA-Z0-9][a-zA-Z0-9_-]{0,63}$' -or @($ScenarioSource).Count -eq 0 -or
            $ScenarioType -notmatch '^[A-Za-z_][A-Za-z0-9_.+]*$' -or -not $ScenarioValidator -or $null -eq $ScenarioObservation) {
            throw 'A local scenario requires an adapter name, source files, probe type, validator and explicit observation selection.'
        }
        $sources=@($ScenarioSource | ForEach-Object {
            $path=Get-GtPath $_; Assert-GtFile $path
            if ([IO.Path]::GetExtension($path) -ne '.cs') { throw 'ScenarioSource must contain C# files.' }
            $path
        } | Select-Object -Unique)
        $validator=Get-GtPath $ScenarioValidator; Assert-GtFile $validator
        if ([IO.Path]::GetExtension($validator) -ne '.ps1') { throw 'ScenarioValidator must be a PowerShell script.' }
        $references=@($ScenarioReferencePath | ForEach-Object {
            $path=Get-GtPath $_; Assert-GtFile $path
            if ([IO.Path]::GetExtension($path) -ne '.dll') { throw 'ScenarioReferencePath must contain DLL files.' }
            $path
        } | Select-Object -Unique)
        $saveScenario=if ($null -eq $ScenarioSaveScenario) { $true } else { [bool]$ScenarioSaveScenario }
        return [pscustomobject]@{ name=$Name; saveScenario=$saveScenario; observation=[bool]$ScenarioObservation; sources=$sources; probeType=$ScenarioType; caseValidator=$validator; referencePaths=$references }
    }
    switch ($Name) {
        'startup' { return [pscustomobject]@{ name=$Name; saveScenario=$false; observation=$false; sources=@(); probeType=$null; caseValidator=$null; referencePaths=@() } }
        'save-smoke' { return [pscustomobject]@{ name=$Name; saveScenario=$true; observation=$false; sources=@((Join-Path $PSScriptRoot 'Probes\SaveSmokeProbe.cs')); probeType='GameTestSaveSmokeProbe'; caseValidator=$null; referencePaths=@() } }
        default { throw 'Unknown adapter. Local scenarios require explicit CLI source, type, validator and observation arguments.' }
    }
}

function Assert-GtInitialSetup([object] $Case, [bool] $SaveScenario) {
    $property=$Case.initialState.PSObject.Properties['setup']
    if ($null -eq $property -or $null -eq $property.Value) { return }
    if (-not $SaveScenario) { throw 'Initial setup requires a saved-game adapter.' }
    $setup=$property.Value
    Assert-GtProperties $setup @('kind','actorSource','actorIndex','powerName','positionOffset','expectedGuestCount') @('kind','actorIndex','powerName','positionOffset','expectedGuestCount')
    if ($setup.kind -ne 'use-power') { throw 'Initial setup kind must be use-power.' }
    if ('actorSource' -notin $setup.PSObject.Properties.Name) { $setup | Add-Member -NotePropertyName actorSource -NotePropertyValue 'party' }
    elseif ($null -eq $setup.actorSource) { $setup.actorSource='party' }
    if ($setup.actorSource -notin @('party','guest')) { throw 'Setup actorSource must be party or guest.' }
    if (($setup.actorIndex -isnot [int] -and $setup.actorIndex -isnot [long]) -or $setup.actorIndex -lt 0 -or $setup.actorIndex -gt [int]::MaxValue) { throw 'Setup actorIndex must be a nonnegative Int32.' }
    if ($setup.powerName -isnot [string] -or [string]::IsNullOrWhiteSpace($setup.powerName) -or $setup.powerName.Length -gt 160) { throw 'Setup powerName must be the complete name of an owned usable power, within 160 characters.' }
    if (@($setup.positionOffset).Count -ne 3) { throw 'Setup positionOffset must contain three integers.' }
    foreach ($offset in $setup.positionOffset) {
        if (($offset -isnot [int] -and $offset -isnot [long]) -or $offset -lt -3 -or $offset -gt 3) { throw 'Setup positionOffset values must be integers within -3..3.' }
    }
    if (@($setup.positionOffset | Where-Object { $_ -ne 0 }).Count -eq 0) { throw 'Setup positionOffset must change position.' }
    if (($setup.expectedGuestCount -isnot [int] -and $setup.expectedGuestCount -isnot [long]) -or $setup.expectedGuestCount -lt 0 -or $setup.expectedGuestCount -gt 32) { throw 'Setup expectedGuestCount must be an integer within 0..32.' }
}

function Read-GtCase([string] $Path, [object] $AdapterDefinition=$null) {
    $case = Read-GtObject $Path
    Assert-GtProperties $case @('schemaVersion','id','adapter','initialState','operation','expected','observation','timeoutSeconds','nativeContentInputs') @('schemaVersion','id','adapter','initialState','operation','expected','observation','timeoutSeconds')
    if (($case.schemaVersion -isnot [int] -and $case.schemaVersion -isnot [long]) -or $case.schemaVersion -ne 1 -or $case.id -isnot [string] -or $case.id -notmatch '^[a-zA-Z0-9][a-zA-Z0-9_-]{0,63}$') { throw 'Invalid case schemaVersion or id.' }
    $adapter=if ($null -eq $AdapterDefinition) { Get-GtAdapter $case.adapter } else { $AdapterDefinition }
    if ($case.adapter -ne $adapter.name) { throw 'Case adapter does not match the explicitly selected scenario.' }
    if ($case.PSObject.Properties['nativeContentInputs']) {
        $contentInputs=$case.nativeContentInputs
        if ($contentInputs -isnot [array] -or
            @($contentInputs | Where-Object { $_ -isnot [string] -or $_ -cnotin @('UserContent','TempSessionData') }).Count -gt 0 -or
            @($contentInputs | Select-Object -Unique).Count -ne $contentInputs.Count) {
            throw 'nativeContentInputs must be an array of unique UserContent or TempSessionData entries.'
        }
    }
    if ($case.timeoutSeconds -isnot [long] -and $case.timeoutSeconds -isnot [int]) { throw 'timeoutSeconds must be an integer.' }
    if ($case.timeoutSeconds -lt 15 -or $case.timeoutSeconds -gt 1800) { throw 'timeoutSeconds must be 15..1800.' }
    if ($adapter.saveScenario) {
        if ($case.timeoutSeconds -lt 30) { throw 'Saved-game timeoutSeconds must be 30..1800.' }
        if ('verifyFocusLoss' -notin $case.operation.PSObject.Properties.Name) { $case.operation | Add-Member -NotePropertyName verifyFocusLoss -NotePropertyValue $false }
        if ($case.operation.verifyFocusLoss -isnot [bool]) { throw 'verifyFocusLoss must be a Boolean.' }
        foreach ($key in @('manualGate','manualGateTimeoutSeconds')) { if ($key -notin $case.operation.PSObject.Properties.Name) { throw "Missing operation property: $key" } }
        if ($case.operation.manualGate -isnot [bool] -or ($case.operation.manualGateTimeoutSeconds -isnot [int] -and $case.operation.manualGateTimeoutSeconds -isnot [long])) { throw 'Manual gate must contain a Boolean and integer seconds.' }
        if ($case.operation.manualGate -and ($case.operation.manualGateTimeoutSeconds -lt 1 -or $case.operation.manualGateTimeoutSeconds -gt $case.timeoutSeconds)) { throw 'manualGateTimeoutSeconds must be 1..timeoutSeconds when manualGate is enabled.' }
        $moveOperation=$case.operation.kind -eq 'move'
        if ($moveOperation -or -not $adapter.caseValidator) {
            Assert-GtProperties $case.operation @('kind','actorSource','actorIndex','offset','manualGate','manualGateTimeoutSeconds','verifyFocusLoss') @('kind','actorIndex','offset','manualGate','manualGateTimeoutSeconds')
        } elseif ($case.operation.kind -isnot [string] -or $case.operation.kind -notmatch '^[a-zA-Z0-9][a-zA-Z0-9_-]{0,63}$') {
            throw 'A local operation must have a valid kind and an explicit scenario validator.'
        }
        if ('actorSource' -notin $case.operation.PSObject.Properties.Name) { $case.operation | Add-Member -NotePropertyName actorSource -NotePropertyValue 'party' }
        elseif ($null -eq $case.operation.actorSource) { $case.operation.actorSource='party' }
        if ($case.operation.actorSource -notin @('party','guest')) { throw 'actorSource must be party or guest.' }
        if (-not $adapter.caseValidator) { Assert-GtProperties $case.expected @('loadedPartyCount','requireUserLocation','requireExploration') @('loadedPartyCount','requireUserLocation','requireExploration') }
        if ($case.operation.actorIndex -isnot [int] -and $case.operation.actorIndex -isnot [long]) { throw 'actorIndex must be an integer.' }
        if ($case.operation.actorIndex -lt 0 -or $case.operation.actorIndex -gt [int]::MaxValue) { throw 'actorIndex must be a nonnegative Int32.' }
        if ($moveOperation) {
            if (@($case.operation.offset).Count -ne 3) { throw 'Move offsets must contain three integers.' }
            foreach ($offset in $case.operation.offset) { if ($offset -isnot [int] -and $offset -isnot [long]) { throw 'Move offsets must be integers.' }; if ([Math]::Abs($offset) -gt 3) { throw 'Smoke movement is limited to three cells per axis.' } }
            if (@($case.operation.offset | Where-Object { $_ -ne 0 }).Count -eq 0) { throw 'A smoke move must change position.' }
        } elseif (-not $adapter.caseValidator) { throw 'Non-move operations require an explicit local scenario validator.' }
        if ($case.expected.loadedPartyCount -isnot [int] -and $case.expected.loadedPartyCount -isnot [long]) { throw 'loadedPartyCount must be an integer.' }
        if ($case.expected.loadedPartyCount -lt 1 -or $case.expected.loadedPartyCount -gt 6 -or $case.expected.requireUserLocation -isnot [bool] -or $case.expected.requireExploration -isnot [bool]) { throw 'Invalid expected initial state.' }
    }
    Assert-GtProperties $case.observation @('enabled') @('enabled')
    if ($case.observation.enabled -isnot [bool]) { throw 'observation.enabled must be a Boolean.' }
    if ($case.observation.enabled -ne $adapter.observation) { throw 'Observation selection must match the fixed adapter.' }
    if ($adapter.caseValidator) { & $adapter.caseValidator $case }
    Assert-GtInitialSetup $case $adapter.saveScenario
    return $case
}

function Get-GtEnvironment([string] $GameExePath, [string] $TargetCommit = 'HEAD') {
    $gameExe = Get-GtPath $GameExePath
    Assert-GtFile $gameExe
    $game = Split-Path -Parent $gameExe
    if ((Test-GtWithin $game $script:GameTestRepo) -or [IO.Path]::GetFileName($gameExe) -ne 'Solasta.exe') { throw 'Specify an installed Solasta.exe outside the repository.' }
    $source = Get-GtSourceIdentity $TargetCommit
    $minimum = [version](Read-GtObject (Join-Path $script:GameTestRepo 'SolastaUnfinishedBusiness\Info.json')).ManagerVersion
    $assemblies = @()
    foreach ($relative in @('Solasta_Data/Managed/Assembly-CSharp.dll','Solasta_Data/Managed/UnityEngine.CoreModule.dll','Solasta_Data/Managed/UnityModManager/UnityModManager.dll','Solasta_Data/Managed/UnityModManager/0Harmony.dll','Solasta_Data/Managed/UnityModManager/dnlib.dll')) {
        $file = Join-Path $game $relative; Assert-GtFile $file
        $version = [Reflection.AssemblyName]::GetAssemblyName($file).Version.ToString()
        if ($relative -like '*/UnityModManager.dll' -and [version]$version -lt $minimum) { throw "Unity Mod Manager $minimum or newer is required; found $version." }
        $snapshot = Join-Path (Join-Path $script:GameTestRepo 'SolastaFiles') $relative
        $assemblies += [ordered]@{ path = $relative; version = $version; sha256 = Get-GtHash $file; snapshotSha256 = $(if (Test-Path -LiteralPath $snapshot) { Get-GtHash $snapshot } else { $null }) }
    }
    foreach ($relative in @('winhttp.dll','doorstop_config.ini','Solasta_Data/Managed/UnityModManager/Params.xml')) { Assert-GtFile (Join-Path $game $relative) }
    $commands = @('git','dotnet','tar','robocopy' | ForEach-Object { $command = Get-Command $_ -ErrorAction Stop; [ordered]@{ name=$_; path=$command.Source } })
    $sdks = @(& dotnet --list-sdks)
    if (-not ($sdks | Where-Object { $_ -match '^(?:9|[1-9]\d)\.' })) { throw '.NET SDK 9 or newer is required.' }
    $project = Join-Path $script:GameTestRepo 'SolastaUnfinishedBusiness\SolastaUnfinishedBusiness.csproj'
    [xml]$xml = [IO.File]::ReadAllText($project)
    $outputPaths = @($xml.SelectNodes('//OutputPath') | ForEach-Object { $_.InnerText })
    $buildInputs=@('BuildCustomLocalPackage.cmd','internal/BuildCustomLocalPackage.ps1','internal/CustomBuildRuntime.patch','internal/PackagedBlenderModels.ps1' | ForEach-Object {
        $path=Join-Path $script:GameTestBuildRoot $_
        [ordered]@{path=$path;sha256=Get-GtHash $path}
    })
    $processState=Get-VerificationProcessState -Name Solasta
    return [ordered]@{ gameExe=$gameExe; gameVersion=[Diagnostics.FileVersionInfo]::GetVersionInfo($gameExe).FileVersion; gameSha256=Get-GtHash $gameExe; minimumManagerVersion=$minimum.ToString(); assemblies=$assemblies; commands=$commands; sdks=$sdks; source=$source; projectOutputPaths=$outputPaths; buildInputs=$buildInputs; gameStopped=($processState.querySucceeded -and $processState.matches.Count -eq 0); gameProcessState=$processState }
}


function Assert-GtRuntimeOwnerStopped($Cleanup) {
    if ($null -eq $Cleanup -or $Cleanup.completed -isnot [bool] -or -not $Cleanup.completed -or
        ($Cleanup.expectedProcessId -isnot [int] -and $Cleanup.expectedProcessId -isnot [long]) -or
        $Cleanup.expectedProcessId -le 0 -or $Cleanup.expectedPath -isnot [string] -or
        -not [IO.Path]::IsPathRooted($Cleanup.expectedPath)) { throw 'Runtime process ownership is incomplete.' }
    $started=([datetime]$Cleanup.expectedStartTimeUtc).ToUniversalTime()
    $state=Get-VerificationProcessState -Name ([IO.Path]::GetFileNameWithoutExtension($Cleanup.expectedPath))
    if (-not $state.querySucceeded) { throw 'Runtime process ownership could not be queried.' }
    foreach ($match in $state.matches) {
        if ($null -eq $match.pid) { throw 'A process identity could not be read.' }
        if ($match.pid -ne $Cleanup.expectedProcessId) { continue }
        $errors=$match.readErrors
        $errorCount=if ($errors -is [Collections.IDictionary]) { $errors.Count } else { @($errors.PSObject.Properties).Count }
        if ($errorCount) { throw 'The runtime process identity could not be read.' }
        if ([Math]::Abs((([datetime]$match.startTimeUtc).ToUniversalTime()-$started).TotalSeconds) -ge 1) { continue }
        if ((Get-GtPath $match.path) -ne (Get-GtPath $Cleanup.expectedPath)) { throw 'The runtime process identity is inconsistent.' }
        throw 'The runtime owner process is still active.'
    }
}

function Get-GtInputValidationEvidence([string]$Path,$Result) {
    $run=Get-GtPath $Path
    Assert-GtTree $run
    $ownership=Read-GtObject (Join-Path $run 'Directory.json')
    if($ownership.schemaVersion -eq 1 -and $ownership.layout -ceq 'Runtime') {
        foreach($field in @('validationOnly','startupOnly','compilationSucceeded','processId','settingsRestored','displaySettingsRestored','probeRemoved','runName','evidenceDirectory','startedUtc','completedUtc','expectedUb','runnerSources')) {
            if($field -notin $Result.PSObject.Properties.Name){throw "Missing runtime validation field: $field"}
        }
        if((Get-GtPath $ownership.directory) -ne $run -or (Get-GtPath $Result.evidenceDirectory) -ne $run -or
            $Result.status -cne 'incomplete' -or $Result.validationOnly -isnot [bool] -or -not $Result.validationOnly -or
            $Result.startupOnly -isnot [bool] -or $Result.startupOnly -or
            $Result.compilationSucceeded -isnot [bool] -or -not $Result.compilationSucceeded -or $null -ne $Result.processId -or
            [string]::IsNullOrWhiteSpace($Result.runName) -or $ownership.requestedName -cne $Result.runName) {throw 'Runtime validation ownership is incomplete.'}
        foreach($field in @('settingsRestored','displaySettingsRestored','probeRemoved')) {
            if($Result.$field -isnot [bool] -or -not $Result.$field){throw 'Runtime validation did not finish without external changes.'}
        }
        foreach($field in @('processCleanup','processStartedUtc','settingsBackups','nativeUserDataIsolation','originalNativeFilesUnchanged')) {
            if($field -in $Result.PSObject.Properties.Name){throw 'Runtime validation contains execution evidence.'}
        }
        foreach($name in @('Transaction.json','Backup','SettingsBackup','Runtime','Error.log','Runtime-ProcessCleanup.json','HarnessResult.json','Probe.log','Runtime-Player.log','Native-Player.log','Native-OriginalFiles-Before.json','Native-OriginalFiles-After.json','Native-UserDataLocation.json','Native-UserData.json')) {
            if(Test-Path -LiteralPath (Join-Path $run $name)){throw 'Runtime validation has execution or failure evidence.'}
        }
        $started=ConvertTo-GtUtcDate $Result.startedUtc;$completed=ConvertTo-GtUtcDate $Result.completedUtc
        if($completed -lt $started){throw 'Runtime validation completion precedes its start.'}
        $installed=Get-GtPath $Result.expectedUb.location
        $game=Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $installed))
        if($installed -ne (Get-GtPath (Join-Path $game 'Mods/SolastaUnfinishedBusiness/SolastaUnfinishedBusiness.dll'))){throw 'Runtime validation has no installed game owner.'}
        $files=[Collections.Generic.List[object]]::new()
        foreach($name in @('Directory.json','Result.json','Compile.log')){$file=Join-Path $run $name;Assert-GtFile $file;$files.Add([pscustomobject]@{path=$file;sha256=Get-GtHash $file})}
        return [pscustomobject]@{run=$run;layout='Runtime';gameDirectory=$game;caseId=('@Runtime:'+$Result.runName);completed=$completed;files=$files.ToArray()}
    }
    if($ownership.schemaVersion -ne 1 -or $ownership.layout -cne 'GameTest' -or
        (Get-GtPath $ownership.directory) -ne $run -or (Get-GtPath $Result.evidenceDirectory) -ne $run -or
        $Result.schemaVersion -ne 1 -or $Result.status -cnotin @('BLOCKED','VALIDATED') -or
        $Result.restored -isnot [bool] -or $Result.restored -or $null -ne $Result.runtimeResult -or
        $Result.operations -cne 'Operations.json' -or @($Result.images).Count -ne 0) {
        throw 'Input validation ownership is incomplete.'
    }
    foreach($name in @('Transaction.json','Backup','Runtime','Error.log')) {
        if(Test-Path -LiteralPath (Join-Path $run $name)){throw 'Input validation has execution or failure evidence.'}
    }
    if('originalSavePreserved' -in $Result.PSObject.Properties.Name -and
        ($Result.originalSavePreserved -isnot [bool] -or -not $Result.originalSavePreserved)) {throw 'Input validation did not preserve its original save.'}
    $started=ConvertTo-GtUtcDate $Result.startedUtc;$completed=ConvertTo-GtUtcDate $Result.completedUtc
    if($completed -lt $started){throw 'Input validation completion precedes its start.'}
    $operations=@(Read-GtObject (Join-Path $run 'Operations.json'))
    $kinds=@('validation-started','stage-verified','environment-verified','validated')
    if($operations.Count -ne $kinds.Count){throw 'Input validation did not finish its validation events.'}
    $previous=$started
    for($index=0;$index -lt $kinds.Count;$index++) {
        $time=ConvertTo-GtUtcDate $operations[$index].utc
        if($operations[$index].kind -cne $kinds[$index] -or $time -lt $previous -or $time -gt $completed) {throw 'Input validation events are incomplete or out of order.'}
        $previous=$time
    }
    $case=Read-GtObject (Join-Path $run 'Case.json');$inputCase=Read-GtObject (Join-Path $run 'InputCase.json')
    $build=Read-GtObject (Join-Path $run 'Build.json');$environment=Read-GtObject (Join-Path $run 'Environment.json')
    if($case.id -cne $Result.caseId -or $inputCase.id -cne $Result.caseId -or $ownership.requestedName -cne $Result.caseId -or
        $build.schemaVersion -ne 1 -or $build.status -cne 'PASS' -or
        (Get-GtPath $build.environment.gameExe) -ne (Get-GtPath $environment.gameExe)) {throw 'Input validation references incompatible input owners.'}
    $files=[Collections.Generic.List[object]]::new()
    foreach($name in @('Directory.json','Result.json','Operations.json','Case.json','InputCase.json','Build.json','Environment.json')) {
        $file=Join-Path $run $name;$files.Add([pscustomobject]@{path=$file;sha256=Get-GtHash $file})
    }
    $inputs=@([pscustomobject]@{path=$case.initialState.settingsFile;sha256=$case.initialState.settingsSha256})
    if('savePath' -in $case.initialState.PSObject.Properties.Name -and $case.initialState.savePath) {
        $inputs+=[pscustomobject]@{path=$case.initialState.savePath;sha256=$case.initialState.saveSha256}
    }
    if('nativePreferences' -in $case.initialState.PSObject.Properties.Name){$inputs+=@($case.initialState.nativePreferences)}
    foreach($entry in $inputs) {
        $file=Get-GtPath $entry.path
        if(-not(Test-GtWithin $file $run) -or $entry.sha256 -notmatch '^[a-fA-F0-9]{64}$' -or
            (Get-GtHash $file) -ine $entry.sha256){throw 'Input validation has a changed or external fixed input.'}
        $files.Add([pscustomobject]@{path=$file;sha256=Get-GtHash $file})
    }
    return [pscustomobject]@{run=$run;layout='GameTest';gameDirectory=(Split-Path -Parent $environment.gameExe);caseId=$Result.caseId;completed=$completed;files=$files.ToArray()}
}

function Test-GtInputValidationProducer([string]$Path,[ValidateSet('GameTest','Runtime')][string]$Layout='GameTest') {
    Assert-GtFile $Path
    $tokens=$null;$errors=$null
    $ast=[Management.Automation.Language.Parser]::ParseFile($Path,[ref]$tokens,[ref]$errors)
    if($errors.Count){throw 'The validation producer cannot be parsed.'}
    if(@($ast.FindAll({param($node)$node -is [Management.Automation.Language.AssignmentStatementAst] -and
        $node.Left.Extent.Text -cin @("`$result['execution']",'$result.execution')},$true)).Count) {
        throw 'The producer records structured execution but the original receipt omitted it.'
    }
    $branches=@($ast.FindAll({param($node) $node -is [Management.Automation.Language.IfStatementAst] -and
        $node.Clauses.Count -eq 1 -and $node.Clauses[0].Item1.Extent.Text -ceq '$ValidateOnly'},$true))
    if($branches.Count -ne 1 -or $null -eq $branches[0].ElseClause -or
        $branches[0].Clauses[0].Item2.Statements.Count -ne 1) {
        throw 'The producer has no isolated input-validation branch.'
    }
    $validation=$branches[0].Clauses[0].Item2.Statements[0]
    if($validation -isnot [Management.Automation.Language.AssignmentStatementAst] -or
        $validation.Left.Extent.Text -cne '$result.reason' -or
        $validation.Right -isnot [Management.Automation.Language.CommandExpressionAst] -or
        $validation.Right.Expression -isnot [Management.Automation.Language.StringConstantExpressionAst]) {
        throw 'The producer validation branch is not a constant result message.'
    }
    if($Layout -ceq 'Runtime') {
        $effects=@($ast.FindAll({param($node)
            ($node -is [Management.Automation.Language.CommandAst] -and $node.GetCommandName() -cin @('New-VerificationNativeUserData','Start-VerificationBackgroundProcess','Start-Process')) -or
            ($node -is [Management.Automation.Language.AssignmentStatementAst] -and
                (($node.Left.Extent.Text -ceq '$settingsBackups' -and $node.Operator -eq [Management.Automation.Language.TokenKind]::PlusEquals) -or
                 ($node.Left.Extent.Text -ceq '$nativeDisplayBackup' -and $node.Right.Extent.Text -ceq 'Get-NativeDisplaySettingsSnapshot') -or
                 ($node.Left.Extent.Text -ceq '$probeCreated' -and $node.Right.Extent.Text -ceq '$true'))) -or
            ($node -is [Management.Automation.Language.InvokeMemberExpressionAst] -and $node.Expression.Extent.Text -ceq '$ummParams' -and $node.Member.Extent.Text -ceq 'Save')
        },$true))
        if($effects.Count -lt 7 -or @($effects|Where-Object {$_.Extent.StartOffset -lt $branches[0].ElseClause.Extent.StartOffset -or $_.Extent.EndOffset -gt $branches[0].ElseClause.Extent.EndOffset}).Count) {
            throw 'The runtime producer does not isolate native state and process creation after validation.'
        }
        return
    }
    $commands=@($branches[0].ElseClause.FindAll({param($node)$node -is [Management.Automation.Language.CommandAst]},$true))
    $transaction=@($commands|Where-Object {$_.GetCommandName() -ceq 'Write-GtJson' -and
        $_.CommandElements.Count -gt 1 -and $_.CommandElements[1].Extent.Text -ceq "(Join-Path `$run 'Transaction.json')"}|Sort-Object {$_.Extent.StartOffset}|Select-Object -First 1)
    $writes=@($ast.FindAll({param($node)$node -is [Management.Automation.Language.CommandAst] -and
        (($node.GetCommandName() -ceq 'Copy-GtFile' -and $node.CommandElements.Count -gt 2 -and
        $node.CommandElements[2].Extent.Text.Contains('$installed')) -or
        ($node.GetCommandName() -ceq 'Write-GtJson' -and $node.CommandElements.Count -gt 1 -and
        $node.CommandElements[1].Extent.Text.Contains('$markerPath')))},$true))
    $native=@($ast.FindAll({param($node)$node -is [Management.Automation.Language.CommandAst] -and
        $node.CommandElements.Count -gt 0 -and $node.CommandElements[0].Extent.Text.Contains('Invoke-RuntimeVerification.ps1')},$true))
    if($transaction.Count -ne 1 -or -not $writes.Count -or @($writes|Where-Object {$_.Extent.StartOffset -lt $transaction[0].Extent.EndOffset -or
        $_.Extent.EndOffset -gt $branches[0].ElseClause.Extent.EndOffset}).Count) {
        throw 'The producer does not persist its transaction before deployment.'
    }
    if($native.Count -ne 1 -or $native[0].Extent.StartOffset -lt $transaction[0].Extent.EndOffset -or
        $native[0].Extent.EndOffset -gt $branches[0].ElseClause.Extent.EndOffset) {throw 'The producer does not isolate native execution after its transaction.'}
}

function New-GtInputValidationAudit([string]$Path,[string]$ProducerSourcePath,[switch]$Preview) {
    $run=Get-GtPath $Path;$result=Read-GtObject (Join-Path $run 'Result.json')
    if('execution' -in $result.PSObject.Properties.Name){throw 'Structured execution records do not need an input audit.'}
    $ownership=Read-GtObject (Join-Path $run 'Directory.json');$layout=[string]$ownership.layout
    $producer=Get-GtPath $ProducerSourcePath;Test-GtInputValidationProducer $producer -Layout $layout
    $canonical=if($layout -ceq 'Runtime'){Join-Path $PSScriptRoot '../runtime-verification/Invoke-RuntimeVerification.ps1'}else{Join-Path $PSScriptRoot 'Invoke-GameTest.ps1'}
    $canonical=Get-GtPath $canonical
    $sources=if($layout -ceq 'Runtime'){$result.runnerSources}else{$result.toolSources}
    $record=@($sources|Where-Object {(Get-GtPath $_.path) -eq $canonical})
    if($record.Count -ne 1 -or (Get-GtHash $producer) -ine $record[0].sha256){throw 'The recorded validation producer has no matching original bytes.'}
    $evidence=Get-GtInputValidationEvidence $run $result
    $archive=Join-Path $run 'InputValidationProducer.ps1'
    $audit=[ordered]@{schemaVersion=1;kind='input-validation';state='non-executing-complete';directory=$run;
        producer=[ordered]@{recordedPath=$canonical;archivePath=$archive;sha256=$record[0].sha256};files=$evidence.files;
        recordedUtc=[datetime]::UtcNow.ToString('O')}
    if(-not $Preview) {
        Assert-GtGameStopped
        if(Test-Path -LiteralPath (Join-Path $evidence.gameDirectory 'Mods/.UBGameTestTransaction.json')){throw 'A recovery transaction still owns this game.'}
        $current=Get-GtInputValidationEvidence $run (Read-GtObject (Join-Path $run 'Result.json'))
        if(($current.files|ConvertTo-Json -Compress) -cne ($audit.files|ConvertTo-Json -Compress)){throw 'Validation input evidence changed during audit.'}
        Copy-GtFile $producer $archive -ExpectedSha256 $record[0].sha256 -SkipIfIdentical
        Write-GtJson (Join-Path $run 'InputValidationAudit.json') $audit
    }
    return [pscustomobject]$audit
}

function Get-GtInputValidationRun([string]$Path,$Result) {
    $auditPath=Join-Path $Path 'InputValidationAudit.json'
    $structured='execution' -in $Result.PSObject.Properties.Name
    if(-not $structured -and -not(Test-Path -LiteralPath $auditPath)){return $null}
    if($structured) {
        $execution=$Result.execution
        $fields=@('validationOnly','requestedDeployment','requestedLaunch','effectiveDeployment','effectiveLaunch','validationComplete','sideEffectsStarted')
        Assert-GtProperties $execution $fields $fields
        foreach($field in $fields){if($execution.$field -isnot [bool]){throw 'Execution lifecycle values must be Boolean.'}}
        if(-not $execution.validationOnly){return $null}
        if(-not $execution.validationComplete -or $execution.sideEffectsStarted -or $execution.effectiveDeployment -or $execution.effectiveLaunch) {
            throw 'Input validation has not completed without execution.'
        }
    }
    $evidence=Get-GtInputValidationEvidence $Path $Result
    if(-not $structured) {
        $audit=Read-GtObject $auditPath
        if($audit.schemaVersion -ne 1 -or $audit.kind -cne 'input-validation' -or $audit.state -cne 'non-executing-complete' -or
            (Get-GtPath $audit.directory) -ne $evidence.run -or
            ($audit.files|ConvertTo-Json -Compress) -cne ($evidence.files|ConvertTo-Json -Compress)) {throw 'Input-validation audit no longer matches its original evidence.'}
        $canonical=if($evidence.layout -ceq 'Runtime'){Get-GtPath (Join-Path $PSScriptRoot '../runtime-verification/Invoke-RuntimeVerification.ps1')}else{Join-Path $PSScriptRoot 'Invoke-GameTest.ps1'}
        $sources=if($evidence.layout -ceq 'Runtime'){$Result.runnerSources}else{$Result.toolSources}
        $record=@($sources|Where-Object {(Get-GtPath $_.path) -eq $canonical})
        if($record.Count -ne 1 -or $audit.producer.recordedPath -ne $record[0].path -or $audit.producer.sha256 -ine $record[0].sha256 -or
            (Get-GtPath $audit.producer.archivePath) -ne (Join-Path $evidence.run 'InputValidationProducer.ps1') -or
            (Get-GtHash $audit.producer.archivePath) -ine $record[0].sha256) {throw 'Input-validation audit lost its recorded producer.'}
        Test-GtInputValidationProducer $audit.producer.archivePath -Layout $evidence.layout
    }
    return [pscustomobject]@{path=$evidence.run;name=(Split-Path -Leaf $evidence.run);caseId=$evidence.caseId;completed=$evidence.completed;
        gameDirectory=$evidence.gameDirectory;buildHash=$null;kind='input-validation';result=$Result}
}

function Get-GtToolRun([string]$Path,$Result) {
    $auditPath=Join-Path $Path 'ToolsAudit.json'
    $legacy=[IO.File]::Exists($auditPath)
    if($legacy) {
        $Result=Read-GtObject $auditPath
        $fields=@('hashRestored','status','recoveryIdempotent','newFileRemoved','utcTicksRestored')
        Assert-GtProperties $Result $fields $fields
        if($Result.status -cne 'PASS'){throw 'Tool audit has not completed.'}
        foreach($field in $fields | Where-Object {$_ -ne 'status'}) {
            if($Result.$field -isnot [bool] -or -not $Result.$field){throw 'Tool audit restoration is incomplete.'}
        }
        $entries=@(Get-ChildItem -LiteralPath $Path -Force)
        if($entries.Count -ne 1 -or $entries[0].PSIsContainer -or $entries[0].Name -cne 'ToolsAudit.json') {
            throw 'Legacy tool audit contains unowned files.'
        }
        $completed=$entries[0].LastWriteTimeUtc
        $identityPath=$auditPath
        $caseId='@ToolAudit'
    } else {
        if($null -eq $Result -or 'kind' -notin $Result.PSObject.Properties.Name -or
            $Result.kind -cnotin @('tool-contracts','tool-storage','tool-verification-storage','tool-storage-inventory')){return $null}
        $storageReport=$Result.kind -cne 'tool-contracts'
        $expectedName=if($storageReport){'ToolStorage'}else{'Contracts'}
        $completedStatuses=if($storageReport){@('PASS','INCOMPLETE')}else{@('PASS')}
        $owner=Read-GtObject (Join-Path $Path 'Directory.json')
        if($Result.schemaVersion -ne 1 -or $Result.status -cnotin $completedStatuses -or
            (-not $storageReport -and $Result.fixtureScope -cne 'isolated') -or (Get-GtPath $Result.evidenceDirectory) -ne (Get-GtPath $Path) -or
            $owner.schemaVersion -ne 1 -or $owner.layout -cne 'GameTest' -or $owner.requestedName -cne $expectedName -or
            (Get-GtPath $owner.directory) -ne (Get-GtPath $Path)) {throw 'Tool contract ownership is incomplete.'}
        $completed=([datetime]$Result.completedUtc).ToUniversalTime()
        if($completed -lt ([datetime]$Result.startedUtc).ToUniversalTime()){throw 'Tool completion precedes its start.'}
        $identityPath=Join-Path $Path 'Result.json'
        $caseId=switch -CaseSensitive ($Result.kind) {
            'tool-storage' {'@ToolStorage'}
            'tool-verification-storage' {'@ToolVerificationStorage'}
            'tool-storage-inventory' {'@ToolStorageInventory'}
            default {'@ToolContracts'}
        }
        if($storageReport){
            foreach($entry in Get-ChildItem -LiteralPath $Path -Force){
                if($entry.PSIsContainer -or $entry.Name -cnotmatch
                    '^(Directory|Result|ResourceLifecycle|RetainedInputs|ReferencesBefore|ResourcePayloads-[01]|AssemblyReceiptLifecycle|AssemblyReceipts-[01]|StorageInventory)\.json$|^(ResourceStorage|AssemblyReceiptStorage|StorageInventory)\.log$'){
                    throw 'Storage report contains unowned files.'
                }
            }
        }
    }
    [pscustomobject]@{path=$Path;name=(Split-Path -Leaf $Path);caseId=$caseId;completed=$completed;
        gameDirectory=$null;buildHash=$null;kind='tool';result=$Result;identityPath=$identityPath}
}

function Assert-GtRuntimeDirectoryOwner([string]$Path,$Result) {
    $ownership=Read-GtObject (Join-Path $Path 'Directory.json')
    if ($ownership.schemaVersion -ne 1 -or $ownership.layout -cne 'Runtime' -or
        (Get-GtPath $ownership.directory) -ne (Get-GtPath $Path) -or
        (Get-GtPath $Result.evidenceDirectory) -ne (Get-GtPath $Path)) { throw 'Runtime directory ownership does not match.' }
}

function Get-GtRuntimeRun([string]$Path,$Result) {
    Assert-GtRuntimeDirectoryOwner $Path $Result
    foreach ($field in @('settingsRestored','displaySettingsRestored','probeRemoved','originalNativeFilesUnchanged')) {
        if ($Result.$field -isnot [bool] -or -not $Result.$field) { throw 'Runtime restoration is incomplete.' }
    }
    if ($Result.status -cnotin @('success','failed','incomplete') -or [string]::IsNullOrWhiteSpace($Result.runName) -or
        $Result.processId -ne $Result.processCleanup.expectedProcessId) { throw 'Runtime restoration is incomplete.' }
    Assert-GtRuntimeOwnerStopped $Result.processCleanup
    $completed=([datetime]$Result.completedUtc).ToUniversalTime()
    if ($completed -lt ([datetime]$Result.startedUtc).ToUniversalTime()) { throw 'Runtime completion precedes its start.' }
    [pscustomobject]@{path=$Path;name=(Split-Path -Leaf $Path);caseId=('@Runtime:'+$Result.runName);completed=$completed;
        gameDirectory=(Split-Path -Parent $Result.processCleanup.expectedPath);buildHash=$null;kind='runtime';result=$Result}
}

function Get-GtNativeUserDataCompanions([string]$Run) {
    $nativeRoot=Get-GtPath (Join-Path $script:GameTestArtifactRoot '.native')
    foreach ($manifest in Get-ChildItem -LiteralPath $Run -Filter 'Native-UserDataLocation.json' -File -Recurse) {
        $location=Read-GtObject $manifest.FullName
        if ('owner' -notin $location.PSObject.Properties.Name -or $location.owner -cnotmatch '^[a-f0-9]{32}$' -or
            'path' -notin $location.PSObject.Properties.Name -or 'evidenceDirectory' -notin $location.PSObject.Properties.Name) {
            throw 'Unrecognized native user-data ownership receipt was retained.'
        }
        $path=Get-GtPath $location.path
        $evidence=Get-GtPath $location.evidenceDirectory
        if ($path -ne (Get-GtPath (Join-Path $nativeRoot $location.owner)) -or
            $evidence -ne (Get-GtPath $manifest.DirectoryName) -or -not (Test-GtWithin $evidence $Run)) {
            throw 'Native user-data receipt does not identify its owned artifact directories.'
        }
        # A previous interrupted cleanup may already have removed this companion.
        if (-not (Test-Path -LiteralPath $path)) { continue }
        Assert-GtTree $path
        $ownerMarker=Join-Path $path '.ub-runtime-userdata'
        $evidenceMarker=Join-Path $path '.ub-runtime-evidence'
        Assert-GtFile $ownerMarker
        Assert-GtFile $evidenceMarker
        if ([IO.File]::ReadAllText($ownerMarker).Trim() -cne $location.owner -or
            (Get-GtPath ([IO.File]::ReadAllText($evidenceMarker).Trim())) -ne $evidence) {
            throw 'Native user-data ownership markers do not match the evidence receipt.'
        }
        [pscustomobject]@{path=$path;owner=$location.owner;evidence=$evidence;locationPath=$manifest.FullName;locationSha256=Get-GtHash $manifest.FullName;bytes=[long]((Get-ChildItem -LiteralPath $path -File -Recurse -Force | Measure-Object Length -Sum).Sum)}
    }
}

function Test-GtStorageCleanupCurrent($Cached, [string]$WrapperPath, [object[]]$OwnerSources,
    [string[]]$WorkDirectories, [string[]]$ActivityFiles) {
    if (-not $Cached -or $Cached.status -ne 'PASS' -or -not $Cached.PSObject.Properties['cleanupSources'] -or
        -not $Cached.PSObject.Properties['workDirectories'] -or
        -not $Cached.PSObject.Properties['cleanupCompletedUtc'] -or -not $Cached.cleanupCompletedUtc) {
        return $false
    }
    $cachedOwners = @($Cached.cleanupSources | Where-Object { $_.path -ine $WrapperPath })
    if (($cachedOwners | ConvertTo-Json -Compress) -cne ($OwnerSources | ConvertTo-Json -Compress)) { return $false }
    foreach ($previous in $Cached.workDirectories) {
        $covered = $false
        foreach ($directory in $WorkDirectories) {
            if (Test-GtWithin $previous $directory) { $covered = $true; break }
        }
        if (-not $covered) { return $false }
    }
    $completed = ConvertTo-GtUtcDate $Cached.cleanupCompletedUtc
    foreach ($path in $ActivityFiles) {
        if (-not [IO.File]::Exists($path)) { continue }
        Assert-GtPlainPath $path
        if ([IO.File]::GetLastWriteTimeUtc($path) -gt $completed) { return $false }
    }
    return $true
}

function Get-GtStorageCleanupCompletedUtc($Cleanup) {
    if (-not $Cleanup -or -not $Cleanup.PSObject.Properties['applied'] -or -not $Cleanup.applied -or
        -not $Cleanup.PSObject.Properties['completedUtc'] -or -not $Cleanup.completedUtc) { return }
    if ($Cleanup.PSObject.Properties['kind'] -and $Cleanup.kind -cne 'tool-storage') { return }
    if ($Cleanup.status -ceq 'PASS') { return $Cleanup.completedUtc }
    if ($Cleanup.status -cne 'INCOMPLETE' -or -not $Cleanup.PSObject.Properties['resourceLifecycle'] -or
        -not $Cleanup.resourceLifecycle -or $Cleanup.resourceLifecycle.status -cne 'references-closed-payloads-planned' -or
        -not $Cleanup.PSObject.Properties['assemblyReceiptLifecycle'] -or $Cleanup.assemblyReceiptLifecycle.status -cne 'planned') {
        return
    }

    # A finished pass can still report protected data above budget and old receipts
    # to review. A deferred or failed pass still needs to be run.
    $operations = @($Cleanup.resourceCleanup) + @($Cleanup.testCleanup, $Cleanup.metadataCleanup)
    if (-not ($operations | Where-Object { -not $_ -or -not $_.completed -or -not $_.applied })) {
        return $Cleanup.completedUtc
    }
}

function Read-GtStorageReferences([string[]]$ReferencePath) {
    $selected=@($ReferencePath)
    $workspaceReferences=Join-Path $script:GameTestArtifactRoot 'StorageReferences.json'
    if ([IO.File]::Exists($workspaceReferences) -and $workspaceReferences -notin $selected) { $selected=@($workspaceReferences)+$selected }
    $inputs=@(foreach($path in $selected | Select-Object -Unique){
        $manifestPath=Get-GtPath $path
        Assert-GtFile $manifestPath
        [ordered]@{path=$manifestPath;sha256=Get-GtHash $manifestPath}
    })
    $identity=($inputs | ForEach-Object { $_.path + [Environment]::NewLine + $_.sha256 }) -join [Environment]::NewLine
    if ($null -ne $script:GtStorageReferenceCache -and $script:GtStorageReferenceCache.identity -ceq $identity) {
        return $script:GtStorageReferenceCache.references
    }
    $paths=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach($inputReference in $inputs){
        $manifestPath=$inputReference.path
        if(Test-GtWithin $manifestPath $script:GameTestArtifactRoot){[void]$paths.Add($manifestPath)}
        $manifest=Read-GtObject $manifestPath
        Assert-GtProperties $manifest @('schemaVersion','paths') @('schemaVersion','paths')
        if($manifest.schemaVersion -ne 1 -or $manifest.paths -isnot [array]){throw 'Invalid storage reference manifest.'}
        $manifestDirectory=[IO.Path]::GetDirectoryName($manifestPath)
        foreach($entry in $manifest.paths){
            if($entry -isnot [string] -or [string]::IsNullOrWhiteSpace($entry)){throw 'Storage references must be paths.'}
            $resolved=if([IO.Path]::IsPathRooted($entry)){Get-GtPath $entry}else{Get-GtPath ([IO.Path]::Combine($manifestDirectory,$entry))}
            if(-not(Test-GtWithin $resolved $script:GameTestArtifactRoot) -and
               -not(Test-GtWithin $resolved $script:AssetAuthoringWorkspace)){throw 'Storage references must identify owned tool workspace paths.'}
            [void]$paths.Add($resolved)
        }
    }
    $ancestors=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach($entry in $paths){
        $parent=$entry
        while($parent -and $ancestors.Add($parent)){
            $parent=[IO.Path]::GetDirectoryName($parent)
        }
    }
    $references=[pscustomobject]@{paths=$paths;ancestors=$ancestors;inputs=$inputs}
    Assert-GtStorageReferences $references
    $script:GtStorageReferenceCache=@{identity=$identity;references=$references}
    return $references
}

function Test-GtStorageReferenceOverlap([string]$Path,$References) {
    $candidate=Get-GtPath $Path
    if($References.ancestors.Contains($candidate)){return $true}
    while($candidate){
        if($References.paths.Contains($candidate)){return $true}
        $candidate=[IO.Path]::GetDirectoryName($candidate)
    }
    return $false
}

function Assert-GtStorageReferences($References) {
    foreach($reference in $References.inputs){
        if((Get-GtHash $reference.path) -ne $reference.sha256){throw 'A storage reference manifest changed during cleanup.'}
    }
}

function Get-GtStorageReferenceText {
    $references=[Text.StringBuilder]::new()
    foreach($folder in @('Cases','Scenarios')){
        $root=Join-Path $PSScriptRoot $folder
        if(-not [IO.Directory]::Exists($root)){continue}
        foreach($file in Get-ChildItem -LiteralPath $root -Recurse -File|Where-Object{$_.Extension -in @('.json','.ps1','.cs','.mjs')}){
            [void]$references.AppendLine([IO.File]::ReadAllText($file.FullName))
        }
    }
    return $references.ToString()
}

function Test-GtNativeUserDataOutput($Companion) {
    foreach ($name in @('Saves','LostSaves','Characters','ExportedCharacters')) {
        $folder=Join-Path $Companion.path $name
        if ([IO.Directory]::Exists($folder)) {
            foreach ($file in [IO.Directory]::EnumerateFiles($folder,'*',[IO.SearchOption]::AllDirectories)) { return $true }
        }
    }

    $content=Get-GtPath (Join-Path $Companion.path 'UserContent')
    $receipt=Join-Path $Companion.evidence 'Native-UserDataInputs.json'
    $inputs=[Collections.Generic.Dictionary[string,string]]::new([StringComparer]::OrdinalIgnoreCase)
    if ([IO.File]::Exists($receipt)) {
        foreach ($entry in @(Read-GtObject $receipt)) {
            if ($entry.relative -notmatch '^UserContent[\\/]') { continue }
            $target=Get-GtPath (Join-Path $Companion.path $entry.relative)
            if (-not (Test-GtWithin $target $content) -or $entry.sha256 -notmatch '^[0-9a-f]{64}$' -or
                $inputs.ContainsKey($target)) { throw 'Invalid user-content staging receipt.' }
            $inputs.Add($target,$entry.sha256)
        }
    }
    if ([IO.Directory]::Exists($content)) {
        foreach ($file in [IO.Directory]::EnumerateFiles($content,'*',[IO.SearchOption]::AllDirectories)) {
            if (-not $inputs.ContainsKey($file) -or (Get-GtHash $file) -ne $inputs[$file]) { return $true }
            [void]$inputs.Remove($file)
        }
    }
    return $inputs.Count -gt 0
}

function Clear-GtNativeUserData {
    [CmdletBinding()]
    param([Parameter(Mandatory=$true)][string]$RunDirectory,[string[]]$ReferencePath=@(),[string[]]$PreserveDirectory=@(),[switch]$Keep,[switch]$Preview)
    $run=Get-GtPath $RunDirectory
    if(-not(Test-GtWithin $run $script:GameTestArtifactRoot) -or $run -eq $script:GameTestArtifactRoot -or (Test-GtWithin $run (Join-Path $script:GameTestArtifactRoot '.native'))){throw 'Native data release requires its owning evidence run.'}
    if(-not [IO.Directory]::Exists($run)){throw 'The owning evidence run does not exist.'}
    Assert-GtTree $run
    $lock=if($Preview){$null}else{Enter-GtLock}
    $journal=$null
    $receiptPath=Join-Path $run 'NativeUserDataRelease.json'
    $journalPath=Join-Path $run 'NativeUserDataRelease.jsonl'
    $actions=[Collections.Generic.List[object]]::new()
    $receipt=[ordered]@{schemaVersion=1;utc=[DateTime]::UtcNow.ToString('O');status='RETAINED';runDirectory=$run;
        preview=[bool]$Preview;resultSha256=$null;runtimeResultSha256=$null;referenceInputs=@();actions=@();reason=$null;journal='NativeUserDataRelease.jsonl'}
    function Write-NativeReleaseEvent([string]$EventName,$Detail){
        if($Preview){return}
        $bytes=[Text.UTF8Encoding]::new($false).GetBytes((([ordered]@{utc=[DateTime]::UtcNow.ToString('O');event=$EventName;detail=$Detail}|ConvertTo-Json -Depth 15 -Compress)+[Environment]::NewLine))
        $journal.Write($bytes,0,$bytes.Length);$journal.Flush($true)
    }
    function Assert-NativeReleaseOwner {
        Assert-GtGameStopped
        Assert-GtStorageReferences $references
        if((Get-GtHash $resultPath) -ne $receipt.resultSha256 -or (Get-GtHash $runtimePath) -ne $runtimeIdentityHash){throw 'A native release result changed during cleanup.'}
        if($transactionPath){
            if((Get-GtHash $transactionPath) -ne $transactionHash){throw 'The native release transaction changed during cleanup.'}
            $transaction=Read-GtObject $transactionPath
            if($transaction.schemaVersion -ne 1 -or $transaction.state -cne 'restored'){throw 'Native release requires complete outer restoration.'}
        }
        if([IO.File]::Exists((Join-Path $runtime.gameDirectory 'Mods/.UBGameTestTransaction.json'))){throw 'A recovery transaction still owns this game.'}
        [void](Get-GtRuntimeRun (Split-Path -Parent $runtimePath) (Read-GtObject $runtimePath))
    }
    function Test-NativeReleaseReference($Companion,[string[]]$PreservedDirectories){
        if(Test-GtStorageReferenceOverlap $Companion.path $references){return $true}
        foreach($path in $PreservedDirectories){
            $resolved=Get-GtPath $path
            if((Test-GtWithin $resolved $Companion.path) -or (Test-GtWithin $Companion.path $resolved)){return $true}
        }
        # Re-read the same case/scenario consumers used by general artifact cleanup.
        return (Get-GtStorageReferenceText).IndexOf($Companion.owner,[StringComparison]::OrdinalIgnoreCase) -ge 0
    }
    try{
        $references=Read-GtStorageReferences $ReferencePath
        $receipt.referenceInputs=$references.inputs
        $resultPath=Join-Path $run 'Result.json'
        $result=Read-GtObject $resultPath
        $receipt.resultSha256=Get-GtHash $resultPath
        $previousRelease=if([IO.File]::Exists($receiptPath)){Read-GtObject $receiptPath}else{$null}
        $transactionPath=$null;$transactionHash=$null
        if([IO.File]::Exists((Join-Path $run 'Transaction.json'))){
            $transactionPath=Join-Path $run 'Transaction.json'
            $transactionHash=Get-GtHash $transactionPath
            $transaction=Read-GtObject $transactionPath
            if($transaction.schemaVersion -ne 1 -or $transaction.state -cne 'restored' -or $result.schemaVersion -ne 1 -or $result.restored -isnot [bool] -or -not $result.restored -or $result.displaySettingsRestored -isnot [bool] -or -not $result.displaySettingsRestored){throw 'Native release requires complete outer restoration.'}
            if((Get-GtPath $result.evidenceDirectory) -ne $run){throw 'Unknown outer evidence ownership.'}
            if('originalSavePreserved' -in $result.PSObject.Properties.Name -and ($result.originalSavePreserved -isnot [bool] -or -not $result.originalSavePreserved)){throw 'The original save was not preserved.'}
            if($result.runtimeResult -isnot [string] -or -not(Test-GtWithin $result.runtimeResult $run)){throw 'Unknown runtime result ownership.'}
            $runtimePath=Get-GtPath $result.runtimeResult
        }else{$runtimePath=$resultPath}
        $runtimeDirectory=Split-Path -Parent $runtimePath
        $runtimeResult=Read-GtObject $runtimePath
        $receipt.runtimeResultSha256=Get-GtHash $runtimePath
        $companions=@(Get-GtNativeUserDataCompanions $run)
        if($companions.Count -eq 0 -and $runtimeResult.PSObject.Properties['compilationSucceeded'] -and
            $runtimeResult.compilationSucceeded -is [bool] -and -not $runtimeResult.compilationSucceeded -and
            $runtimeResult.status -ceq 'failed' -and $null -eq $runtimeResult.processId -and
            -not (Test-Path -LiteralPath (Join-Path $runtimeDirectory 'Native-OriginalFiles-Before.json'))) {
            # Compilation failed before the runner could copy any user settings or saves.
            Assert-GtRuntimeDirectoryOwner $runtimeDirectory $runtimeResult
            $receipt.status='NO_NATIVE_DATA'
            $receipt.journal=$null
            return [pscustomobject]$receipt
        }
        $runtime=Get-GtRuntimeRun $runtimeDirectory $runtimeResult
        if($transactionPath -and (Get-GtPath $transaction.gameDirectory) -ne (Get-GtPath $runtime.gameDirectory)){throw 'Outer and runtime game ownership differ.'}
        $runtimeIdentityHash=$receipt.runtimeResultSha256
        if(-not $Preview){
            Assert-GtPlainPath $receiptPath;Assert-GtPlainPath $journalPath
            $journal=[IO.File]::Open($journalPath,[IO.FileMode]::Append,[IO.FileAccess]::Write,[IO.FileShare]::Read)
        }
        Write-NativeReleaseEvent 'release-started' ([ordered]@{resultSha256=$receipt.resultSha256;runtimeResultSha256=$receipt.runtimeResultSha256;referenceInputs=$references.inputs})
        foreach($companion in $companions){
            $companionRuntimePath=Join-Path $companion.evidence 'Result.json'
            if($companionRuntimePath -ne $runtimePath){
                $runtimePath=$companionRuntimePath
                $runtime=Get-GtRuntimeRun $companion.evidence (Read-GtObject $runtimePath)
                $runtimeIdentityHash=Get-GtHash $runtimePath
                if($transactionPath -and (Get-GtPath $transaction.gameDirectory) -ne (Get-GtPath $runtime.gameDirectory)){throw 'Outer and runtime game ownership differ.'}
            }
            $action=[ordered]@{kind='native-user-data';path=$companion.path;owner=$companion.owner;bytes=$companion.bytes;applied=$false;reason=$null;
                locationSha256=$companion.locationSha256;runtimeResult=$runtimePath;runtimeResultSha256=$runtimeIdentityHash}
            $actions.Add($action)
            if($Keep -or (Test-NativeReleaseReference $companion $PreserveDirectory)){$action.reason='explicit-native-data-reference';continue}
            if(Test-GtNativeUserDataOutput $companion){$action.reason='unexported-native-output';continue}
            # Process checks precede the final fresh reference, marker and output reads.
            Assert-NativeReleaseOwner
            if(Test-NativeReleaseReference $companion $PreserveDirectory){$action.reason='late-native-data-reference';continue}
            Assert-GtStorageReferences $references
            $confirmed=@(Get-GtNativeUserDataCompanions $run|Where-Object path -eq $companion.path)
            if($confirmed.Count -ne 1 -or $confirmed[0].locationSha256 -ne $companion.locationSha256){throw 'Native user-data ownership changed before deletion.'}
            if(Test-GtNativeUserDataOutput $companion){$action.reason='late-unexported-native-output';continue}
            Write-NativeReleaseEvent 'action-planned' $action
            if(-not $Preview){
                Remove-Item -LiteralPath $companion.path -Recurse -Force
                if(Test-Path -LiteralPath $companion.path){throw 'Native user data still exists after release.'}
                $action.applied=$true
                Write-NativeReleaseEvent 'action-complete' $action
            }
        }
        $receipt.status=if(-not $companions.Count){
            if($previousRelease -and $previousRelease.schemaVersion -eq 1 -and $previousRelease.runDirectory -eq $run -and
                $previousRelease.resultSha256 -eq $receipt.resultSha256 -and $previousRelease.status -in @('RELEASED','ALREADY_RELEASED')){'ALREADY_RELEASED'}else{'NO_NATIVE_DATA'}
        }elseif(@($actions|Where-Object{$_.reason}).Count){'RETAINED'}elseif($Preview){'PREVIEW'}else{'RELEASED'}
        $receipt.reason=if($receipt.status -eq 'RETAINED'){'Native data is still owned by a dependency or produced output.'}else{$null}
        Write-NativeReleaseEvent 'release-completed' ([ordered]@{status=$receipt.status;actions=$actions.ToArray()})
    }catch{
        $receipt.status='RETAINED';$receipt.reason=$_.Exception.Message
        if($null -ne $journal){Write-NativeReleaseEvent 'release-retained' @{reason=$receipt.reason}}
    }finally{
        $receipt.actions=$actions.ToArray()
        try{if(-not $Preview){Write-GtJson $receiptPath $receipt}}finally{
            if($null -ne $journal){$journal.Dispose()}
            if($null -ne $lock){$lock.ReleaseMutex();$lock.Dispose()}
        }
    }
    return [pscustomobject]$receipt
}
