using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MelonLoader.Installer.Core.Utilities.Signing
{
    public class EndOfCentralDirectory
    {

        public static readonly uint SIGNATURE = 0x06054b50;
        public ushort NumberOfDisk
        {
            get; set;
        }
        public ushort CDStartDisk
        {
            get; set;
        }
        public ushort NumberOfCDsOnDisk
        {
            get; set;
        }
        public ushort NumberOfCDs
        {
            get; set;
        }
        public uint SizeOfCD
        {
            get; set;
        }
        public uint OffsetOfCD
        {
            get; set;
        }
        public byte[] Comment
        {
            get; set;
        }

        public EndOfCentralDirectory(FileMemory memory)
        {
            uint signature = memory.ReadUInt();
            if (signature != SIGNATURE)
                throw new Exception("Invalid EndOfCentralDirectory signature " + signature.ToString("X4"));
            NumberOfDisk = memory.ReadUShort();
            CDStartDisk = memory.ReadUShort();
            NumberOfCDsOnDisk = memory.ReadUShort();
            NumberOfCDs = memory.ReadUShort();
            SizeOfCD = memory.ReadUInt();
            OffsetOfCD = memory.ReadUInt();
            var commentLength = memory.ReadUShort();
            Comment = memory.ReadBytes(commentLength);
        }

        public static long FindPosition(FileMemory memory)
        {
            long fileLength = memory.Length();
            int tailLength = (int)Math.Min(65557, fileLength);
            long tailStart = fileLength - tailLength;
            memory.Position = tailStart;
            byte[] tail = memory.ReadBytes(tailLength);
            for (int i = tail.Length - 22; i >= 0; i--)
            {
                if (BitConverter.ToUInt32(tail, i) == SIGNATURE &&
                    i + 22 + BitConverter.ToUInt16(tail, i + 20) == tail.Length)
                {
                    return tailStart + i;
                }
            }
            throw new InvalidDataException("ZIP End of Central Directory not found.");
        }

        public void Write(FileMemory memory)
        {
            memory.WriteUInt(SIGNATURE);
            memory.WriteUShort(NumberOfDisk);
            memory.WriteUShort(CDStartDisk);
            memory.WriteUShort(NumberOfCDsOnDisk);
            memory.WriteUShort(NumberOfCDs);
            memory.WriteUInt(SizeOfCD);
            memory.WriteUInt(OffsetOfCD);
            memory.WriteUShort((ushort)Comment.Length);
            memory.WriteBytes(Comment);
        }

    }
}
