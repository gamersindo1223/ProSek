using System.Collections.Generic;
using System.IO;
using System.Text;

namespace AnimeStudio
{
    public class WebFile
    {
        public List<StreamFile> fileList;

        private class WebData
        {
            public int dataOffset;
            public int dataLength;
            public string path;

            public override string ToString()
            {
                var sb = new StringBuilder();
                sb.Append($"dataOffset: 0x{dataOffset:X8} | ");
                sb.Append($"dataOffset: 0x{dataLength:X8} | ");
                sb.Append($"path: {path}");
                return sb.ToString();
            }
        }

        public WebFile(EndianBinaryReader reader)
        {
            reader.Endian = EndianType.LittleEndian;
            var signature = reader.ReadStringToNull();
            var headLength = reader.ReadInt32();
            if (signature != "UnityWebData1.0" || headLength < reader.Position || headLength > reader.Length)
                throw new InvalidDataException("Invalid UnityWebData header.");
            var dataList = new List<WebData>();
            Logger.Verbose($"Header size: 0x{headLength:X8}");
            while (reader.BaseStream.Position < headLength)
            {
                if (headLength - reader.Position < 3 * sizeof(int))
                    throw new InvalidDataException("Incomplete UnityWebData entry.");
                var data = new WebData();
                data.dataOffset = reader.ReadInt32();
                data.dataLength = reader.ReadInt32();
                var pathLength = reader.ReadInt32();
                if (pathLength < 0 || pathLength > headLength - reader.Position ||
                    data.dataOffset < headLength || data.dataLength < 0 || data.dataLength > reader.Length - data.dataOffset)
                    throw new InvalidDataException("Invalid UnityWebData entry range.");
                Logger.Verbose($"Path length: {pathLength}");
                data.path = Encoding.UTF8.GetString(reader.ReadBytes(pathLength));
                Logger.Verbose($"Web data Info: {data}");
                dataList.Add(data);
            }
            Logger.Verbose("Writing files to streams...");
            fileList = new List<StreamFile>(dataList.Count);
            for (int i = 0; i < dataList.Count; i++)
            {
                var data = dataList[i];
                var file = new StreamFile();
                file.path = data.path;
                file.fileName = Path.GetFileName(data.path);
                reader.BaseStream.Position = data.dataOffset;
                file.stream = new MemoryStream(reader.ReadBytes(data.dataLength));
                fileList.Add(file);
            }
        }
    }
}
