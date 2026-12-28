using System.Collections.Generic;
using wSpot.Services;
using Xunit;

namespace wSpot.Tests
{
    public class EverythingClientTests
    {
        [Fact]
        public void BuildTerms_SplitsWordsAndStripsQuotesAndLeadingDashes()
        {
            var terms = EverythingClient.BuildTerms("  \"project report\"  -draft /final  ");

            Assert.Equal(4, terms.Count);
            Assert.Equal("project", terms[0]);
            Assert.Equal("report", terms[1]);
            Assert.Equal("draft", terms[2]);
            Assert.Equal("final", terms[3]);
        }

        [Fact]
        public void BuildTerms_EmptyString_ReturnsEmptyList()
        {
            var terms = EverythingClient.BuildTerms("   ");
            Assert.Empty(terms);
        }

        [Fact]
        public void ParsePaths_FiltersInvalidAndDeduplicates()
        {
            var input = new List<string>
            {
                @"C:\Projects\wSpot\file1.txt",
                "Not a valid path",
                @"\relative\path\file.txt",
                "",
                @"c:\projects\wspot\file1.txt", // duplicate (case-insensitive)
                @"\\Server\Share\doc.pdf",     // network UNC path
                @"D:\Photos\vacation.jpg"
            };

            var parsed = EverythingClient.ParsePaths(input);

            Assert.Equal(3, parsed.Count);
            Assert.Equal(@"C:\Projects\wSpot\file1.txt", parsed[0]);
            Assert.Equal(@"\\Server\Share\doc.pdf", parsed[1]);
            Assert.Equal(@"D:\Photos\vacation.jpg", parsed[2]);
        }

        [Fact]
        public void BuildIpcQuery_IncludesScopeExclusionsAndTerms()
        {
            var terms = EverythingClient.BuildTerms("db project");

            string fileQuery = EverythingClient.BuildIpcQuery(terms, foldersOnly: false);
            string folderQuery = EverythingClient.BuildIpcQuery(terms, foldersOnly: true);

            string expectedWinExclusion = "!" + System.Environment.GetFolderPath(System.Environment.SpecialFolder.Windows).TrimEnd('\\', '/') + "\\";
            Assert.StartsWith("file: ", fileQuery);
            Assert.Contains(expectedWinExclusion, fileQuery);
            Assert.Contains(@"!\AppData\", fileQuery);
            Assert.Contains("db project", fileQuery);

            Assert.StartsWith("folder: ", folderQuery);
            Assert.Contains(@"!\node_modules\", folderQuery);
            Assert.Contains("db project", folderQuery);
        }

        [Fact]
        public void ParseList2Reply_ParsesFullPathEntriesCorrectly()
        {
            string[] expected = { @"D:\Sem 5\wSpot", @"C:\Users\aniru\Desktop\Resume.pdf" };
            byte[][] strBytes =
            {
                System.Text.Encoding.Unicode.GetBytes(expected[0] + "\0"),
                System.Text.Encoding.Unicode.GetBytes(expected[1] + "\0")
            };

            const int listHeaderSize = 20; // 5 DWORDs
            const int itemSize = 8;        // 2 DWORDs
            int dataStart = listHeaderSize + expected.Length * itemSize;

            int item0Offset = dataStart;
            int item0BlockSize = 4 + strBytes[0].Length;
            int item1Offset = item0Offset + item0BlockSize;
            int totalSize = item1Offset + 4 + strBytes[1].Length;

            byte[] buffer = new byte[totalSize];
            using (var ms = new System.IO.MemoryStream(buffer))
            using (var bw = new System.IO.BinaryWriter(ms))
            {
                // EVERYTHING_IPC_LIST2
                bw.Write((uint)2);          // totitems
                bw.Write((uint)2);          // numitems
                bw.Write((uint)0);          // offset
                bw.Write((uint)0x00000004); // request_flags = FULL_PATH_AND_NAME
                bw.Write((uint)14);         // sort_type = DATE_MODIFIED_DESCENDING

                // EVERYTHING_IPC_ITEM2[0]
                bw.Write((uint)1);          // flags = folder
                bw.Write((uint)item0Offset);

                // EVERYTHING_IPC_ITEM2[1]
                bw.Write((uint)0);          // flags = file
                bw.Write((uint)item1Offset);

                // Item 0 payload: charLen + UTF-16 null-terminated string
                bw.Write((uint)expected[0].Length);
                bw.Write(strBytes[0]);

                // Item 1 payload: charLen + UTF-16 null-terminated string
                bw.Write((uint)expected[1].Length);
                bw.Write(strBytes[1]);
            }

            System.IntPtr ptr = System.Runtime.InteropServices.Marshal.AllocHGlobal(buffer.Length);
            try
            {
                System.Runtime.InteropServices.Marshal.Copy(buffer, 0, ptr, buffer.Length);
                var results = EverythingIpcClient.ParseList2Reply(ptr, buffer.Length);

                Assert.Equal(2, results.Count);
                Assert.Equal(expected[0], results[0]);
                Assert.Equal(expected[1], results[1]);
            }
            finally
            {
                System.Runtime.InteropServices.Marshal.FreeHGlobal(ptr);
            }
        }
    }
}
