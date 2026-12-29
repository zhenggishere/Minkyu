using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MelonLoader.Installer.Core.Utilities.Signing
{
    public class DataDescriptor
    {
        public static readonly uint SIGNATURE = 0x08074b50;

        public uint CRC32
        {
            get; set;
        }
        public uint CompressedSize
        {
            get; set;
        }
        public uint UncompressedSize
        {
            get; set;
        }

        public DataDescriptor(FileMemory memory)
        {
            uint signature = memory.ReadUInt();
            if (signature != SIGNATURE)
                throw new Exception("Invalid DataDescriptor signature " + signature.ToString("X4"));
            CRC32 = memory.ReadUInt();
            CompressedSize = memory.ReadUInt();
            UncompressedSize = memory.ReadUInt();
        }

        public void Write(FileMemory memory)
        {
            memory.WriteUInt(SIGNATURE);
            memory.WriteUInt(CRC32);
            memory.WriteUInt(CompressedSize);
            memory.WriteUInt(UncompressedSize);
        }

    }
}
