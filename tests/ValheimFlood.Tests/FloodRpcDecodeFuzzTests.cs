#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Mono.Cecil;
using Mono.Cecil.Cil;
using ValheimFlood.Core;
using Xunit;

namespace ValheimFlood.Tests
{
    /// <summary>
    /// Malformed ZPackage wire-format fuzzing &amp; decode boundary tests for ValheimFlood RPC payloads
    /// (VF_RegisterPieceReq, VF_ShopPurchaseReq, VF_HostCommandReq, VF_CustomBasinSync, VF_ArmadaWaveSync,
    /// VF_BotSync), plus static Mono.Cecil 0.11.6 verification that every FloodRpcBus RPC_* handler
    /// guards malformed packets cleanly.
    /// </summary>
    public class FloodRpcDecodeFuzzTests
    {
        private const int MaxCustomBasinBytes = 262144;
        private const int MaxBotEntries = 32;
        private const int MaxStringLength = 4096;
        private const float MaxCoordAbs = 50000f;

        /// <summary>
        /// Pure-C# wire-format decoder mirroring Valheim's ZPackage binary stream (BinaryReader)
        /// with strict bounds, finite-float, and allocation-cap validation.
        /// </summary>
        private static class SafeFloodPacketDecoder
        {
            public static bool TryDecodeRegisterPieceReq(byte[] bytes, out string prefab, out float x, out float y, out float z)
            {
                prefab = string.Empty;
                x = y = z = 0f;
                if (bytes == null || bytes.Length < 21) return false;

                try
                {
                    using var ms = new MemoryStream(bytes, writable: false);
                    using var br = new BinaryReader(ms, Encoding.UTF8);
                    _ = br.ReadInt64(); // ZDOID.UserID
                    _ = br.ReadUInt32(); // ZDOID.ID
                    if (!TryReadBoundedString(br, 128, out prefab)) return false;
                    x = br.ReadSingle();
                    y = br.ReadSingle();
                    z = br.ReadSingle();
                    return !string.IsNullOrWhiteSpace(prefab) && IsValidCoord(x) && IsValidCoord(y) && IsValidCoord(z);
                }
                catch
                {
                    return false;
                }
            }

            public static bool TryDecodeShopPurchaseReq(byte[] bytes, out string itemId)
            {
                itemId = string.Empty;
                if (bytes == null || bytes.Length == 0) return false;

                try
                {
                    using var ms = new MemoryStream(bytes, writable: false);
                    using var br = new BinaryReader(ms, Encoding.UTF8);
                    if (!TryReadBoundedString(br, 128, out itemId)) return false;
                    return !string.IsNullOrWhiteSpace(itemId);
                }
                catch
                {
                    return false;
                }
            }

            public static bool TryDecodeHostCommandReq(byte[] bytes, out string cmd, out string arg1, out string arg2)
            {
                cmd = arg1 = arg2 = string.Empty;
                if (bytes == null || bytes.Length < 3) return false;

                try
                {
                    using var ms = new MemoryStream(bytes, writable: false);
                    using var br = new BinaryReader(ms, Encoding.UTF8);
                    if (!TryReadBoundedString(br, 64, out cmd)) return false;
                    if (!TryReadBoundedString(br, 128, out arg1)) return false;
                    if (!TryReadBoundedString(br, 128, out arg2)) return false;
                    return !string.IsNullOrWhiteSpace(cmd);
                }
                catch
                {
                    return false;
                }
            }

            public static bool TryDecodeCustomBasinSync(byte[] bytes, out string basinName, out int payloadLength)
            {
                basinName = string.Empty;
                payloadLength = 0;
                if (bytes == null || bytes.Length < 5) return false;

                try
                {
                    using var ms = new MemoryStream(bytes, writable: false);
                    using var br = new BinaryReader(ms, Encoding.UTF8);
                    if (!TryReadBoundedString(br, 128, out basinName)) return false;
                    int declaredLen = br.ReadInt32();
                    if (declaredLen <= 0 || declaredLen > MaxCustomBasinBytes) return false;
                    if (ms.Length - ms.Position < declaredLen) return false;
                    byte[] data = br.ReadBytes(declaredLen);
                    payloadLength = data.Length;
                    return !string.IsNullOrWhiteSpace(basinName) && payloadLength == declaredLen;
                }
                catch
                {
                    return false;
                }
            }

            public static bool TryDecodeArmadaWaveSync(byte[] bytes, out ArmadaWaveSyncData? result)
            {
                result = null;
                if (bytes == null || bytes.Length < 30) return false;

                try
                {
                    using var ms = new MemoryStream(bytes, writable: false);
                    using var br = new BinaryReader(ms, Encoding.UTF8);
                    int wave = br.ReadInt32();
                    int total = br.ReadInt32();
                    if (!TryReadBoundedString(br, 256, out string title)) return false;
                    int enemies = br.ReadInt32();
                    float timer = br.ReadSingle();
                    bool isIntermission = br.ReadBoolean();
                    byte hazards = br.ReadByte();
                    float hullPct = br.ReadSingle();
                    int kills = br.ReadInt32();
                    int repairs = br.ReadInt32();

                    if (wave < 0 || total <= 0 || total > 64 || enemies < 0 || enemies > 512) return false;
                    if (!IsFinite(timer) || timer < 0f || !IsFinite(hullPct)) return false;
                    if (kills < 0 || repairs < 0) return false;

                    result = new ArmadaWaveSyncData
                    {
                        WaveNumber = wave,
                        TotalWaves = total,
                        WaveTitle = title,
                        EnemiesRemaining = enemies,
                        WaveTimerSec = timer,
                        IsIntermission = isIntermission,
                        ActiveHazardsBitmask = hazards,
                        FlagshipHullPct = Math.Clamp(hullPct, 0f, 1f),
                        TotalKills = kills,
                        TotalRepairs = repairs
                    };
                    return true;
                }
                catch
                {
                    return false;
                }
            }

            public static bool TryDecodeBotSyncCount(byte[] bytes, out int count)
            {
                count = 0;
                if (bytes == null || bytes.Length < 4) return false;

                try
                {
                    using var ms = new MemoryStream(bytes, writable: false);
                    using var br = new BinaryReader(ms, Encoding.UTF8);
                    int declared = br.ReadInt32();
                    if (declared < 0 || declared > MaxBotEntries) return false;
                    count = declared;
                    return true;
                }
                catch
                {
                    return false;
                }
            }

            private static bool TryReadBoundedString(BinaryReader br, int maxChars, out string value)
            {
                value = string.Empty;
                int byteLen = Read7BitEncodedIntSafe(br);
                if (byteLen < 0 || byteLen > Math.Min(MaxStringLength, maxChars * 4))
                {
                    return false;
                }

                Stream s = br.BaseStream;
                if (s.Length - s.Position < byteLen)
                {
                    return false;
                }

                byte[] raw = br.ReadBytes(byteLen);
                if (raw.Length != byteLen) return false;
                string decoded = Encoding.UTF8.GetString(raw);
                if (decoded.Length > maxChars) return false;
                for (int i = 0; i < decoded.Length; i++)
                {
                    if (char.IsControl(decoded[i]))
                    {
                        return false;
                    }
                }

                value = decoded;
                return true;
            }

            private static int Read7BitEncodedIntSafe(BinaryReader br)
            {
                int count = 0;
                int shift = 0;
                for (int i = 0; i < 5; i++)
                {
                    if (br.BaseStream.Position >= br.BaseStream.Length) return -1;
                    byte b = br.ReadByte();
                    count |= (b & 0x7F) << shift;
                    if ((b & 0x80) == 0) return count;
                    shift += 7;
                }

                return -1;
            }

            private static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
            private static bool IsValidCoord(float v) => IsFinite(v) && Math.Abs(v) <= MaxCoordAbs;
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(4)]
        [InlineData(12)]
        [InlineData(20)]
        public void TruncatedPackets_RejectedCleanlyWithoutUnhandledExceptions(int truncatedLength)
        {
            byte[] validArmada = BuildValidArmadaPacket();
            byte[] slice = truncatedLength == 0
                ? Array.Empty<byte>()
                : validArmada.Take(Math.Min(truncatedLength, validArmada.Length)).ToArray();

            Assert.False(SafeFloodPacketDecoder.TryDecodeArmadaWaveSync(slice, out _));
            Assert.False(SafeFloodPacketDecoder.TryDecodeRegisterPieceReq(slice, out _, out _, out _, out _));
            Assert.False(SafeFloodPacketDecoder.TryDecodeCustomBasinSync(slice, out _, out _));
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(int.MinValue)]
        [InlineData(999_999)]
        [InlineData(int.MaxValue)]
        public void OversizedOrNegativeCounts_RejectedBeforeAllocation(int maliciousCount)
        {
            using var msBot = new MemoryStream();
            using (var bw = new BinaryWriter(msBot, Encoding.UTF8, leaveOpen: true))
            {
                bw.Write(maliciousCount);
            }
            Assert.False(SafeFloodPacketDecoder.TryDecodeBotSyncCount(msBot.ToArray(), out _));

            using var msBasin = new MemoryStream();
            using (var bw = new BinaryWriter(msBasin, Encoding.UTF8, leaveOpen: true))
            {
                bw.Write("MyHarbor");
                bw.Write(maliciousCount);
            }
            Assert.False(SafeFloodPacketDecoder.TryDecodeCustomBasinSync(msBasin.ToArray(), out _, out _));
        }

        [Theory]
        [InlineData(float.NaN, 5605f, 4096f)]
        [InlineData(-4096f, float.PositiveInfinity, 4096f)]
        [InlineData(-4096f, 5605f, float.NegativeInfinity)]
        [InlineData(1e9f, 5605f, 4096f)]
        public void NonFiniteOrOutOfSectorCoordinates_RejectedCleanly(float x, float y, float z)
        {
            using var ms = new MemoryStream();
            using (var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
            {
                bw.Write(12345L);
                bw.Write(99u);
                bw.Write("wood_floor");
                bw.Write(x);
                bw.Write(y);
                bw.Write(z);
            }

            Assert.False(SafeFloodPacketDecoder.TryDecodeRegisterPieceReq(ms.ToArray(), out _, out _, out _, out _));
        }

        [Fact]
        public void ValidPacketsAndHostileStrings_RoundTripAndRejectMalformedInputs()
        {
            // Valid ArmadaWaveSync round-trip
            byte[] validArmada = BuildValidArmadaPacket();
            Assert.True(SafeFloodPacketDecoder.TryDecodeArmadaWaveSync(validArmada, out ArmadaWaveSyncData? decoded));
            Assert.NotNull(decoded);
            Assert.Equal(3, decoded!.WaveNumber);
            Assert.Equal(5, decoded.TotalWaves);
            Assert.Equal("Wave 3: Ashen Brood & Bonemaw", decoded.WaveTitle);
            Assert.Equal(7, decoded.EnemiesRemaining);
            Assert.Equal(0.82f, decoded.FlagshipHullPct, precision: 2);

            // Hostile control-char string & 100KB string rejected
            using var msCtrl = new MemoryStream();
            using (var bw = new BinaryWriter(msCtrl, Encoding.UTF8, leaveOpen: true))
            {
                bw.Write("start\0\r\n");
                bw.Write("ClassicFlood");
                bw.Write("MeadhallBasin");
            }
            Assert.False(SafeFloodPacketDecoder.TryDecodeHostCommandReq(msCtrl.ToArray(), out _, out _, out _));

            using var msHuge = new MemoryStream();
            using (var bw = new BinaryWriter(msHuge, Encoding.UTF8, leaveOpen: true))
            {
                bw.Write(new string('A', 100_000));
            }
            Assert.False(SafeFloodPacketDecoder.TryDecodeShopPurchaseReq(msHuge.ToArray(), out _));

            // Deterministic random garbage byte fuzzing (50 packets, seed 4242) never throws
            var rng = new Random(4242);
            for (int i = 0; i < 50; i++)
            {
                byte[] garbage = new byte[rng.Next(0, 128)];
                rng.NextBytes(garbage);
                _ = SafeFloodPacketDecoder.TryDecodeArmadaWaveSync(garbage, out _);
                _ = SafeFloodPacketDecoder.TryDecodeRegisterPieceReq(garbage, out _, out _, out _, out _);
                _ = SafeFloodPacketDecoder.TryDecodeHostCommandReq(garbage, out _, out _, out _);
                _ = SafeFloodPacketDecoder.TryDecodeCustomBasinSync(garbage, out _, out _);
            }
        }

        [Fact]
        public void FloodRpcBus_CompiledHandlers_WrapPacketReadsInTryCatchAndEnforceCustomBasinCap()
        {
            var (modPath, managedDir) = HookCheckTests.LocateArtifacts();
            using var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(managedDir);
            resolver.AddSearchDirectory(Path.GetDirectoryName(modPath)!);

            using var modAssembly = AssemblyDefinition.ReadAssembly(
                modPath,
                new ReaderParameters { AssemblyResolver = resolver, ReadSymbols = false });

            TypeDefinition? rpcBus = modAssembly.MainModule.GetType("ValheimFlood.Match.FloodRpcBus");
            Assert.NotNull(rpcBus);

            var rpcHandlers = rpcBus!.Methods
                .Where(m => m.Name.StartsWith("RPC_", StringComparison.Ordinal))
                .ToList();

            Assert.True(rpcHandlers.Count >= 23, $"Expected >= 23 RPC_* handlers in FloodRpcBus, found {rpcHandlers.Count}.");

            var unguarded = new List<string>();
            foreach (MethodDefinition handler in rpcHandlers)
            {
                bool hasCatch = handler.HasBody && handler.Body.ExceptionHandlers.Any(eh => eh.HandlerType == ExceptionHandlerType.Catch);
                if (!hasCatch)
                {
                    unguarded.Add(handler.Name);
                }
            }

            Assert.True(
                unguarded.Count == 0,
                "Every FloodRpcBus RPC_* handler must wrap ZPackage reads in try/catch to survive malformed network packets. Missing: " +
                string.Join(", ", unguarded));

            // Verify MaxCustomBasinBytes cap exists on FloodRpcBus
            FieldDefinition? maxBasinCap = rpcBus.Fields.FirstOrDefault(f => f.Name == "MaxCustomBasinBytes");
            Assert.NotNull(maxBasinCap);
            Assert.Equal(MaxCustomBasinBytes, Convert.ToInt32(maxBasinCap!.Constant));
        }

        private static byte[] BuildValidArmadaPacket()
        {
            using var ms = new MemoryStream();
            using (var bw = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
            {
                bw.Write(3);
                bw.Write(5);
                bw.Write("Wave 3: Ashen Brood & Bonemaw");
                bw.Write(7);
                bw.Write(64.5f);
                bw.Write(false);
                bw.Write(ArmadaWaveSyncData.HazardSquall);
                bw.Write(0.82f);
                bw.Write(14);
                bw.Write(3);
            }

            return ms.ToArray();
        }
    }
}
