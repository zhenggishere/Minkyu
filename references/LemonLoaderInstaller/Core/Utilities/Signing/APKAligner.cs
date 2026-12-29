using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace MelonLoader.Installer.Core.Utilities.Signing
{
    public class APKAligner
    {
        private const long MaxZip32Value = 0xFFFFFFFEL;

        public static void AlignApk(string path)
        {
            string tempPath = path + ".align." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (FileMemory memory = new FileMemory(fs))
                using (FileStream outFs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (FileMemory outMemory = new FileMemory(outFs))
                {
                    memory.Position = EndOfCentralDirectory.FindPosition(memory);
                    List<CentralDirectoryFileHeader> cDs = new List<CentralDirectoryFileHeader>();
                    EndOfCentralDirectory eocd = new EndOfCentralDirectory(memory);
                    if (eocd.OffsetOfCD == uint.MaxValue || eocd.SizeOfCD == uint.MaxValue || eocd.NumberOfCDsOnDisk == ushort.MaxValue)
                        throw new InvalidDataException("ZIP64 APKs are not supported by this signer.");

                    memory.Position = eocd.OffsetOfCD;
                    for (int i = 0; i < eocd.NumberOfCDsOnDisk; i++)
                    {
                        CentralDirectoryFileHeader cd = new CentralDirectoryFileHeader(memory);
                        if (cd.Offset == uint.MaxValue || cd.CompressedSize == uint.MaxValue || cd.UncompressedSize == uint.MaxValue)
                            throw new InvalidDataException("ZIP64 APK entries are not supported by this signer.");

                        var nextCD = memory.Position;
                        memory.Position = cd.Offset;
                        LocalFileHeader lfh = new LocalFileHeader(memory);
                        long dataStart = memory.Position;
                        if (lfh.CompressionMethod == 0)
                        {
                            int padding = (int)((outMemory.Position + 30 + lfh.FileName.Length + lfh.ExtraField.Length) % 4);
                            if (padding > 0)
                            {
                                padding = 4 - padding;
                                if (lfh.ExtraField.Length + padding > ushort.MaxValue)
                                    throw new InvalidDataException("ZIP extra field exceeds maximum length.");
                                lfh.ExtraField = lfh.ExtraField.Concat(new byte[padding]).ToArray();
                            }
                        }

                        if (outMemory.Position > MaxZip32Value)
                            throw new InvalidDataException("APK exceeds this signer's supported ZIP size.");
                        cd.Offset = (uint)outMemory.Position;
                        lfh.Write(outMemory);
                        memory.Position = dataStart;
                        memory.CopyTo(outMemory, cd.CompressedSize);
                        if ((lfh.GeneralPurposeFlag & 0x08) != 0)
                        {
                            DataDescriptor dd = new DataDescriptor(memory);
                            dd.Write(outMemory);
                        }
                        cDs.Add(cd);
                        memory.Position = nextCD;
                    }

                    if (outMemory.Position > MaxZip32Value)
                        throw new InvalidDataException("APK exceeds this signer's supported ZIP size.");
                    eocd.OffsetOfCD = (uint)outMemory.Position;
                    foreach (CentralDirectoryFileHeader cd in cDs)
                    {
                        cd.Write(outMemory);
                    }

                    long cdSize = outMemory.Position - eocd.OffsetOfCD;
                    if (cdSize > MaxZip32Value || cDs.Count > ushort.MaxValue - 1)
                        throw new InvalidDataException("APK exceeds this signer's supported ZIP size.");
                    eocd.NumberOfCDs = (ushort)cDs.Count;
                    eocd.NumberOfCDsOnDisk = (ushort)cDs.Count;
                    eocd.SizeOfCD = (uint)cdSize;
                    eocd.Write(outMemory);
                    outFs.Flush();
                }

                File.Move(tempPath, path, true);
            }
            finally
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
        }

    }
}
