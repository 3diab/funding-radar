using System;

namespace FundingRadar.Core.Models;

public class CompanyLibraryFile
{
    public long Id { get; set; }
    public long EntryId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int Size { get; set; }
    public byte[] Data { get; set; } = Array.Empty<byte>();
}
