using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace MoonLauncher.Core.Game.Bedrock.Gdk
{
    internal sealed class XvcContentKey
    {
        public readonly byte[] KeyId;
        public readonly byte[] TweakKey;
        public readonly byte[] DataKey;

        public XvcContentKey(byte[] bytes)
        {
            if (bytes == null || bytes.Length != 48)
                throw new ArgumentException("CIK must be 48 bytes", nameof(bytes));
            KeyId = new byte[16];
            TweakKey = new byte[16];
            DataKey = new byte[16];
            Buffer.BlockCopy(bytes, 0, KeyId, 0, 16);
            Buffer.BlockCopy(bytes, 16, TweakKey, 0, 16);
            Buffer.BlockCopy(bytes, 32, DataKey, 0, 16);
        }
    }

    internal sealed class XvcContainer : IDisposable
    {
        private const ulong HeaderInclSignatureSize = 12288;
        private const int PageSize = 4096;

        private readonly FileStream _stream;
        private readonly BinaryReader _reader;

        private ulong _hashTreePageCount;
        private ulong _hashTreePageOffset;
        private ulong _mutableDataOffset;
        private bool _dataIntegrity;
        private bool _resiliency;
        private ulong _hashTreeLevels;
        private ulong _xvdUserDataOffset;
        private bool _hasSegmentMetadata;

        private SegmentMetadataHeader _segmentMetadataHeader;
        private Segment[] _segments = new Segment[0];
        private string[] _segmentPaths = new string[0];

        private XvcInfo _xvcInfo;
        private XvcRegionHeader[] _xvcRegions = new XvcRegionHeader[0];
        private XvcUpdateSegment[] _xvcUpdateSegments = new XvcUpdateSegment[0];

        private UserDataHeader _userDataHeader;
        private readonly Dictionary<string, byte[]> _userDataContents = new Dictionary<string, byte[]>();

        private int _hashEntryLength;

        private MsiXvdHeader Header { get; set; }

        public bool IsEncrypted { get; private set; }

        public XvcContainer(string filePath)
        {
            if (!File.Exists(filePath))
                throw new FileNotFoundException("找不到基岩版安装包", filePath);

            _stream = File.Open(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            _reader = new BinaryReader(_stream);
        }

        public void Parse()
        {
            _stream.Position = 0;
            ParseFileHeader();
            _resiliency = Header.Volumes.HasFlag(XvdVolumeAttributes.ResiliencyEnabled);
            _dataIntegrity = !Header.Volumes.HasFlag(XvdVolumeAttributes.DataIntegrityDisabled);
            _hashTreePageCount = CalculateNumberHashPages(out _hashTreeLevels, Header.NumberOfHashedPages, _resiliency);
            _mutableDataOffset = PageToOffset(Header.EmbeddedXvdPageCount) + HeaderInclSignatureSize;
            _hashTreePageOffset = Header.MutableDataLength + _mutableDataOffset;
            _xvdUserDataOffset = (_dataIntegrity ? PageToOffset(_hashTreePageCount) : 0) + _hashTreePageOffset;

            ParseUserData();
            if (_userDataContents.ContainsKey("SegmentMetadata.bin"))
                ParseSegment();
            ParseArea();
        }

        private void ParseFileHeader()
        {
            var size = Marshal.SizeOf(typeof(MsiXvdHeader));
            Header = ReadStruct<MsiXvdHeader>(_reader.ReadBytes(size));
            IsEncrypted = !Header.Volumes.HasFlag(XvdVolumeAttributes.EncryptionDisabled);
            _hashEntryLength = IsEncrypted ? 20 : 24;
        }

        private void ParseUserData()
        {
            _stream.Position = (long)_xvdUserDataOffset;
            var data = new byte[Header.UserDataLength];
            ReadFully(_stream, data);
            using (var reader = new BinaryReader(new MemoryStream(data)))
            {
                _userDataHeader = ReadStruct<UserDataHeader>(reader.ReadBytes(Marshal.SizeOf(typeof(UserDataHeader))));
                if (_userDataHeader.Type != XvdUserDataType.PackageFiles) return;

                reader.BaseStream.Position = _userDataHeader.Length;
                var filesHeader = ReadStruct<UserDataPackageFilesHeader>(
                    reader.ReadBytes(Marshal.SizeOf(typeof(UserDataPackageFilesHeader))));

                var fileCount = (int)filesHeader.FileCount;
                var entrySize = Marshal.SizeOf(typeof(UserDataPackageFileEntry));
                var entries = ReadStructs<UserDataPackageFileEntry>(
                    reader.ReadBytes(entrySize * fileCount), fileCount);

                foreach (var entry in entries)
                {
                    reader.BaseStream.Position = _userDataHeader.Length + entry.Offset;
                    var content = reader.ReadBytes((int)entry.Size);
                    _userDataContents[entry.FilePath] = content;
                }
            }
        }

        private void ParseSegment()
        {
            using (var reader = new BinaryReader(new MemoryStream(_userDataContents["SegmentMetadata.bin"])))
            {
                _segmentMetadataHeader = ReadStruct<SegmentMetadataHeader>(
                    reader.ReadBytes(Marshal.SizeOf(typeof(SegmentMetadataHeader))));
                _hasSegmentMetadata = true;

                var count = (int)_segmentMetadataHeader.SegmentCount;
                _segments = ReadStructs<Segment>(reader.ReadBytes(Marshal.SizeOf(typeof(Segment)) * count), count);
                _segmentPaths = new string[count];

                var pathsOffset = _segmentMetadataHeader.HeaderLength + _segmentMetadataHeader.SegmentCount * 16u;
                for (var i = 0; i < _segments.Length; i++)
                {
                    reader.BaseStream.Position = pathsOffset + _segments[i].PathOffset;
                    var bytes = reader.ReadBytes(_segments[i].PathLength * 2);
                    _segmentPaths[i] = Encoding.Unicode.GetString(bytes);
                }
            }
        }

        private void ParseArea()
        {
            var offset = PageToOffset(Header.UserDataPageCount) + _xvdUserDataOffset;
            _stream.Position = (long)offset;

            var data = new byte[Header.XvcDataLength];
            ReadFully(_stream, data);
            using (var reader = new BinaryReader(new MemoryStream(data)))
            {
                _xvcInfo = ReadStruct<XvcInfo>(reader.ReadBytes(Marshal.SizeOf(typeof(XvcInfo))));
                if (_xvcInfo.Version < 1) return;

                var regionSize = Marshal.SizeOf(typeof(XvcRegionHeader));
                _xvcRegions = ReadStructs<XvcRegionHeader>(
                    reader.ReadBytes(regionSize * (int)_xvcInfo.RegionCount), (int)_xvcInfo.RegionCount);

                var updateSize = Marshal.SizeOf(typeof(XvcUpdateSegment));
                _xvcUpdateSegments = ReadStructs<XvcUpdateSegment>(
                    reader.ReadBytes(updateSize * (int)_xvcInfo.UpdateSegmentCount), (int)_xvcInfo.UpdateSegmentCount);
            }
        }

        public void Extract(string outputDirectory, IList<XvcContentKey> keys,
            IProgress<double> progress, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (keys == null || keys.Count == 0)
                throw new ArgumentException("At least one content key is required", nameof(keys));
            if (!_hasSegmentMetadata || _segments.Length == 0)
                throw new InvalidOperationException("安装包内没有文件段信息，可能不是有效的 GDK 包");
            if (_xvcUpdateSegments.Length == 0)
                throw new InvalidOperationException("安装包内没有可解包的区域信息");

            foreach (var path in _segmentPaths)
                _ = XvcExtractor.SafeCombinePath(outputDirectory, path);
            Directory.CreateDirectory(outputDirectory);

            var decoders = new List<XvcDecoder>();
            try
            {
                foreach (var key in keys)
                    decoders.Add(new XvcDecoder(key));

                ulong totalBytes = 0;
                foreach (var segment in _segments)
                    totalBytes += segment.FileSize;
                ulong writtenBytes = 0;
                var firstSegmentOffset = PageToOffset(_xvcUpdateSegments[0].PageNum);

                foreach (var region in _xvcRegions)
                {
                    token.ThrowIfCancellationRequested();

                    if (region.FirstSegmentIndex >= _segments.Length || region.Length == 0) continue;
                    if (region.FirstSegmentIndex == 0 && firstSegmentOffset != region.Offset) continue;

                    var decoderIndex = ResolveDecoderIndex(region.KeyId, keys);
                    ExtractRegion(outputDirectory, decoders[decoderIndex], (uint)region.Id, region.Offset, region.Length,
                        region.FirstSegmentIndex, IsEncrypted && region.KeyId != ushort.MaxValue,
                        totalBytes, ref writtenBytes, progress, token);
                }
            }
            finally
            {
                foreach (var decoder in decoders)
                    decoder.Dispose();
            }
            progress?.Report(100.0);
        }

        private int ResolveDecoderIndex(ushort regionKeyId, IList<XvcContentKey> keys)
        {
            if (_xvcInfo.EncryptionKeyIds != null && regionKeyId < _xvcInfo.EncryptionKeyIds.Length)
            {
                var expectedId = _xvcInfo.EncryptionKeyIds[regionKeyId].KeyId;
                if (expectedId != null && expectedId.Length == 16)
                {
                    for (var i = 0; i < keys.Count; i++)
                    {
                        if (ByteArraysEqual(keys[i].KeyId, expectedId))
                            return i;
                    }
                }
            }
            return 0;
        }

        private static bool ByteArraysEqual(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (var i = 0; i < a.Length; i++)
                if (a[i] != b[i]) return false;
            return true;
        }

        private void ExtractRegion(string outputDirectory, XvcDecoder decoder, uint regionId,
            ulong regionStartOffset, ulong regionLength, uint startSegmentIndex, bool shouldDecrypt,
            ulong totalBytes, ref ulong writtenBytes, IProgress<double> progress, CancellationToken token)
        {
            var tweak = new byte[16];
            if (shouldDecrypt)
            {
                WriteUInt32LittleEndian(tweak, 4, regionId);
                Buffer.BlockCopy(Header.VdUid, 0, tweak, 8, 8);
            }

            var buffer = new byte[1024 * 1024];
            var hashBuffer = new byte[1024 * 1024];
            var decryptBuffer = new byte[4096];
            var plainBuffer = new byte[4096];

            var needDataRead = true;
            var needHashRead = _dataIntegrity;
            var bufferOffset = 0;
            long regionPosition = (long)regionStartOffset;

            var hashFileOffset = (long)CalculateHashEntryBlockOffset(
                GetPageOffset(regionStartOffset - _xvdUserDataOffset), out var hashEntryId);
            var hashEntryOffset = (int)(hashEntryId * 24);
            var segmentIndex = startSegmentIndex;
            var pageCounter = 0;
            var totalPages = (long)GetPageOffset(regionLength);
            long pagesSinceReport = 0;

            while (_segments.Length > segmentIndex && totalPages > pageCounter)
            {
                token.ThrowIfCancellationRequested();
                var fileSize = _segments[segmentIndex].FileSize;
                var relativePath = _segmentPaths[segmentIndex];
                var path = XvcExtractor.SafeCombinePath(outputDirectory, relativePath);
                var directory = Path.GetDirectoryName(path);
                Directory.CreateDirectory(outputDirectory);
                if (directory != null) Directory.CreateDirectory(directory);

                using (var file = File.Open(path, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    var remaining = fileSize;
                    do
                    {
                        token.ThrowIfCancellationRequested();
                        var writeLength = (int)Math.Min(remaining, PageSize);

                        if (needHashRead)
                        {
                            _stream.Position = hashFileOffset;
                            ReadFully(_stream, hashBuffer);
                            needHashRead = false;
                        }

                        if (needDataRead)
                        {
                            _stream.Position = regionPosition;
                            ReadFully(_stream, buffer);
                            needDataRead = false;
                        }

                        if (_dataIntegrity)
                        {
                            if (shouldDecrypt)
                            {
                                var tweakValue = ReadUInt32LittleEndian(hashBuffer, hashEntryOffset + _hashEntryLength);
                                WriteUInt32LittleEndian(tweak, 0, tweakValue);
                            }

                            hashEntryOffset += 24;
                            hashEntryId++;
                            if (hashEntryId == 170)
                            {
                                hashEntryId = 0;
                                hashEntryOffset += 16;
                            }

                            if (hashEntryOffset == hashBuffer.Length)
                            {
                                hashFileOffset += hashEntryOffset;
                                hashEntryOffset = 0;
                                hashEntryId = 0;
                                needHashRead = true;
                            }
                        }

                        if (shouldDecrypt)
                        {
                            Buffer.BlockCopy(buffer, bufferOffset, decryptBuffer, 0, PageSize);
                            decoder.Decrypt(decryptBuffer, plainBuffer, tweak);
                            file.Write(plainBuffer, 0, writeLength);
                        }
                        else
                        {
                            file.Write(buffer, bufferOffset, writeLength);
                        }

                        remaining -= (uint)writeLength;
                        writtenBytes += (ulong)writeLength;
                        bufferOffset += PageSize;
                        if (bufferOffset == buffer.Length)
                        {
                            regionPosition += bufferOffset;
                            bufferOffset = 0;
                            needDataRead = true;
                        }

                        pageCounter++;
                        pagesSinceReport++;
                        if (progress != null && pagesSinceReport >= 16)
                        {
                            pagesSinceReport = 0;
                            progress.Report(totalBytes == 0 ? 100.0 : Math.Min(100.0, writtenBytes * 100.0 / totalBytes));
                        }
                    } while (remaining != 0);
                }

                segmentIndex++;
            }
        }

        private static uint ReadUInt32LittleEndian(byte[] buffer, int offset)
        {
            return (uint)(buffer[offset] | (buffer[offset + 1] << 8) | (buffer[offset + 2] << 16) | (buffer[offset + 3] << 24));
        }

        private static void WriteUInt32LittleEndian(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)(value & 0xFF);
            buffer[offset + 1] = (byte)((value >> 8) & 0xFF);
            buffer[offset + 2] = (byte)((value >> 16) & 0xFF);
            buffer[offset + 3] = (byte)((value >> 24) & 0xFF);
        }

        private ulong CalculateHashEntryBlockOffset(ulong blockNo, out ulong hashEntryId)
        {
            var index = ComputeHashBlockIndex(Header.Kind, _hashTreeLevels, Header.NumberOfHashedPages,
                blockNo, 0, out hashEntryId, _resiliency);
            return _hashTreePageOffset + PageToOffset(index);
        }

        private static ulong CalculateNumberHashPages(out ulong hashTreeLevels, ulong hashedPagesCount, bool resilient)
        {
            var count = (hashedPagesCount + 170 - 1) / 170;
            hashTreeLevels = 1;
            if (count > 1)
            {
                ulong previous = 2;
                while (previous > 1)
                {
                    ulong next = 0;
                    switch (hashTreeLevels)
                    {
                        case 0: next = (hashedPagesCount + 170 - 1) / 170; break;
                        case 1: next = (hashedPagesCount + 28900 - 1) / 28900; break;
                        case 2: next = (hashedPagesCount + 4913000 - 1) / 4913000; break;
                        case 3: next = (hashedPagesCount + 835210000 - 1) / 835210000; break;
                    }

                    previous = next;
                    hashTreeLevels++;
                    count += next;
                }
            }

            if (resilient) count *= 2;
            return count;
        }

        private static ulong ComputeHashBlockIndex(XvdKind imageType, ulong hashTreeDepth, ulong totalHashedPages,
            ulong dataBlockIndex, uint currentHashLevel, out ulong entryIndexInHashBlock, bool isResilient = false)
        {
            entryIndexInHashBlock = 0;
            if (imageType > XvdKind.Dynamic || currentHashLevel > 3)
                return 65535;

            entryIndexInHashBlock = currentHashLevel == 0
                ? dataBlockIndex % 170
                : dataBlockIndex / LevelMultiplier(currentHashLevel) % 170;

            if (currentHashLevel == 3) return 0;

            var result = dataBlockIndex / LevelMultiplier(currentHashLevel + 1);
            hashTreeDepth -= currentHashLevel + 1;

            if (currentHashLevel == 0 && hashTreeDepth != 0)
            {
                result += (totalHashedPages + LevelMultiplier(2) - 1) / LevelMultiplier(2);
                hashTreeDepth--;
            }

            if ((currentHashLevel == 0 || currentHashLevel == 1) && hashTreeDepth != 0)
            {
                result += (totalHashedPages + LevelMultiplier(3) - 1) / LevelMultiplier(3);
                hashTreeDepth--;
            }

            if (hashTreeDepth != 0)
                result += (totalHashedPages + LevelMultiplier(4) - 1) / LevelMultiplier(4);

            if (isResilient) result *= 2;
            return result;
        }

        private static ulong LevelMultiplier(ulong level)
        {
            return (ulong)Math.Pow(170.0, level);
        }

        private static ulong PageToOffset(ulong pages) => pages * PageSize;
        private static ulong GetPageOffset(ulong bytes) => bytes / PageSize;

        private static void ReadFully(Stream stream, byte[] buffer)
        {
            var total = 0;
            while (total < buffer.Length)
            {
                var read = stream.Read(buffer, total, buffer.Length - total);
                if (read <= 0) break;
                total += read;
            }
        }

        private static T ReadStruct<T>(byte[] bytes) where T : struct
        {
            var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                return (T)Marshal.PtrToStructure(handle.AddrOfPinnedObject(), typeof(T));
            }
            finally
            {
                handle.Free();
            }
        }

        private static T[] ReadStructs<T>(byte[] bytes, int count) where T : struct
        {
            var handle = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                var address = handle.AddrOfPinnedObject();
                var size = Marshal.SizeOf(typeof(T));
                var result = new T[count];
                for (var i = 0; i < count; i++)
                    result[i] = (T)Marshal.PtrToStructure(new IntPtr(address.ToInt64() + size * i), typeof(T));
                return result;
            }
            finally
            {
                handle.Free();
            }
        }

        public void Dispose()
        {
            _reader.Dispose();
            _stream.Dispose();
        }
    }

    internal sealed class XvcDecoder : IDisposable
    {
        private readonly Aes _tweakAes;
        private readonly Aes _dataAes;
        private readonly ICryptoTransform _tweakEncryptor;
        private readonly ICryptoTransform _dataDecryptor;

        public XvcDecoder(XvcContentKey key)
        {
            _tweakAes = CreateAes(key.TweakKey);
            _dataAes = CreateAes(key.DataKey);
            _tweakEncryptor = _tweakAes.CreateEncryptor();
            _dataDecryptor = _dataAes.CreateDecryptor();
        }

        internal int Decrypt(byte[] input, byte[] output, byte[] tweakIv)
        {
            if (input == null || output == null) return 0;
            return Decrypt(input, 0, output, 0, Math.Min(input.Length, output.Length), tweakIv, 0);
        }

        internal int Decrypt(byte[] input, int inputOffset, byte[] output, int outputOffset, int length, byte[] tweakIv, int tweakOffset)
        {
            if (tweakIv == null || tweakIv.Length - tweakOffset < 16) return 0;
            if (input == null || output == null) return 0;
            var maxLength = Math.Min(input.Length - inputOffset, output.Length - outputOffset);
            var effectiveLength = Math.Min(length, maxLength);
            if (effectiveLength <= 0) return 0;

            var blockCount = effectiveLength / 16;
            if (blockCount == 0) return 0;

            var tweak = new byte[16];
            Buffer.BlockCopy(tweakIv, tweakOffset, tweak, 0, 16);
            var encryptedTweak = new byte[16];
            _tweakEncryptor.TransformBlock(tweak, 0, 16, encryptedTweak, 0);

            var totalBytes = blockCount * 16;
            var inputBuffer = new byte[totalBytes];
            var outputBuffer = new byte[totalBytes];
            var tweaks = new byte[totalBytes];

            for (var i = 0; i < blockCount; i++)
            {
                var offset = i * 16;
                Buffer.BlockCopy(encryptedTweak, 0, tweaks, offset, 16);
                for (var j = 0; j < 16; j++)
                    inputBuffer[offset + j] = (byte)(input[inputOffset + offset + j] ^ encryptedTweak[j]);
                MultiplyGf128(encryptedTweak);
            }

            var written = _dataDecryptor.TransformBlock(inputBuffer, 0, totalBytes, outputBuffer, 0);
            if (written <= 0) return 0;

            for (var i = 0; i < written; i++)
                output[outputOffset + i] = (byte)(outputBuffer[i] ^ tweaks[i]);

            return written;
        }

        private static Aes CreateAes(byte[] key)
        {
            var aes = Aes.Create();
            aes.KeySize = 128;
            aes.Mode = CipherMode.ECB;
            aes.Padding = PaddingMode.None;
            aes.Key = key;
            return aes;
        }

        private static void MultiplyGf128(byte[] iv)
        {
            var high = (iv[15] >> 7) & 1;
            var low = (iv[7] >> 7) & 1;

            for (var i = 7; i > 0; i--)
                iv[i] = (byte)((iv[i] << 1) | (iv[i - 1] >> 7));
            iv[0] <<= 1;

            for (var i = 15; i > 8; i--)
                iv[i] = (byte)((iv[i] << 1) | (iv[i - 1] >> 7));
            iv[8] <<= 1;

            if (low != 0) iv[8] ^= 1;
            if (high != 0) iv[0] ^= 135;
        }

        public void Dispose()
        {
            _tweakEncryptor.Dispose();
            _dataDecryptor.Dispose();
            _tweakAes.Dispose();
            _dataAes.Dispose();
        }
    }

    [Flags]
    internal enum XvdVolumeAttributes : uint
    {
        ReadOnly = 1,
        EncryptionDisabled = 2,
        DataIntegrityDisabled = 4,
        LegacySectorSize = 8,
        ResiliencyEnabled = 0x10,
        SraReadOnly = 0x20,
        RegionIdInXts = 0x40,
        EraSpecific = 0x80
    }

    internal enum XvdKind : uint
    {
        Fixed,
        Dynamic
    }

    internal enum XvdUserDataType : uint
    {
        PackageFiles
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ExtEntry
    {
        public uint Code;
        public uint Length;
        public ulong Offset;
        public uint DataLength;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    internal struct MsiXvdHeader
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 512)]
        public byte[] Signature;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        public char[] Magic;

        public XvdVolumeAttributes Volumes;
        public uint FormatVersion;
        public long FileTimeCreated;
        public ulong DriveSize;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] VdUid;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] UdUid;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] TopHashBlockHash;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] OriginalXvcDataHash;

        public XvdKind Kind;
        public uint Category;
        public uint EmbeddedXvdLength;
        public uint UserDataLength;
        public uint XvcDataLength;
        public uint DynamicHeaderLength;
        public uint BlockSize;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)]
        public ExtEntry[] ExtEntries;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        public ushort[] Capabilities;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] PeCatalogHash;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] EmbeddedXvdPdUid;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] Reserved13C;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] KeyMaterial;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public byte[] UserDataHash;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public char[] SandboxId;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] ProductId;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] PdUid;

        public ushort PackageVersion1;
        public ushort PackageVersion2;
        public ushort PackageVersion3;
        public ushort PackageVersion4;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public ushort[] PeCatalogCaps;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 128)]
        public byte[] PeCatalogs;

        public uint WriteableExpirationDate;
        public uint WriteablePolicyFlags;
        public uint PersistentLocalStorageSize;
        public byte MutableDataPageCount;
        public byte Unknown271;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] Unknown272;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 10)]
        public byte[] Reserved282;

        public long SequenceNumber;
        public ushort Unknown1;
        public ushort Unknown2;
        public ushort Unknown3;
        public ushort Unknown4;
        public uint OdkKeyslotId;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 2900)]
        public byte[] Reserved2A0;

        public ulong ResilientDataOffset;
        public uint ResilientDataLength;

        public ulong MutableDataLength => MutableDataPageCount * 4096UL;
        public ulong UserDataPageCount => BytesToPages(UserDataLength);
        public ulong XvcInfoPageCount => BytesToPages(XvcDataLength);
        public ulong EmbeddedXvdPageCount => BytesToPages(EmbeddedXvdLength);
        public ulong DynamicHeaderPageCount => BytesToPages(DynamicHeaderLength);
        public ulong DrivePageCount => BytesToPages(DriveSize);

        public ulong NumberOfHashedPages =>
            DrivePageCount + UserDataPageCount + XvcInfoPageCount + DynamicHeaderPageCount;

        private static ulong BytesToPages(ulong bytes) => (bytes + 4095) / 4096;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
    internal struct SegmentMetadataHeader
    {
        public uint Magic;
        public uint Version0;
        public uint Version1;
        public uint HeaderLength;
        public uint SegmentCount;
        public uint FilePathsLength;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] PDUID;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 60)]
        public byte[] Unknown;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1, Size = 16)]
    internal struct Segment
    {
        public ushort Flags;
        public ushort PathLength;
        public uint PathOffset;
        public ulong FileSize;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
    internal struct UserDataHeader
    {
        public uint Length;
        public uint Version;
        public XvdUserDataType Type;
        public uint Unknown;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
    internal struct UserDataPackageFilesHeader
    {
        public uint Version;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string PackageFullName;

        public uint FileCount;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
    internal struct UserDataPackageFileEntry
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string FilePath;

        public uint Size;
        public uint Offset;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    internal struct XvcEncryptionKeyId
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] KeyId;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    internal struct XvcInfo
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public byte[] ContentId;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 192)]
        public XvcEncryptionKeyId[] EncryptionKeyIds;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)]
        public byte[] Description;

        public uint Version;
        public uint RegionCount;
        public uint Flags;
        public ushort PaddingD1C;
        public ushort KeyCount;
        public uint UnknownD20;
        public uint InitialPlayRegionId;
        public ulong InitialPlayOffset;
        public long FileTimeCreated;
        public uint PreviewRegionId;
        public uint UpdateSegmentCount;
        public ulong PreviewOffset;
        public ulong UnusedSpace;
        public uint RegionSpecifierCount;

        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 84)]
        public byte[] ReservedD54;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
    internal struct XvcRegionHeader
    {
        public uint Id;
        public ushort KeyId;
        public ushort Padding6;
        public uint Flags;
        public uint FirstSegmentIndex;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string Description;

        public ulong Offset;
        public ulong Length;
        public ulong Hash;
        public ulong Unknown68;
        public ulong Unknown70;
        public ulong Unknown78;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    internal struct XvcUpdateSegment
    {
        public uint PageNum;
        public ulong Hash;
    }
}
