// listing <program.exe> <out.json>: the machine code of each function of a Windows program, by the ranges in its .pdata.
// A function is called `f` and its address; a call names its target so. The same code in two programs reads the same but
// for these names. Windows only: a Linux program of puckc has no such ranges.
using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Iced.Intel;

var file = File.ReadAllBytes(args[0]);
uint At(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(offset));
int header = (int)At(0x3c), sections = file[header + 6], optional = header + 24;
int table = optional + BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(header + 20));

// Where the byte at an address lies in the file.
int Raw(uint address) {
    for (int k = 0; k < sections; k++) {
        int o = table + k * 40;
        uint start = At(o + 12), size = Math.Max(At(o + 8), At(o + 16));
        if (address >= start && address < start + size) { return (int)(address - start + At(o + 20)); }
    }
    throw new InvalidDataException($"No section has the address {address:x}.");
}

var formatter = new IntelFormatter();
var options = formatter.Options;
options.HexPrefix = "0x"; options.HexSuffix = ""; options.UppercaseHex = false; options.LeadingZeros = false;
options.SmallHexNumbersInDecimal = true; options.SignedImmediateOperands = true; options.FirstOperandCharIndex = 0;
options.SpaceAfterOperandSeparator = true; options.SpaceBetweenMemoryAddOperators = true; options.ScaleBeforeIndex = true;
options.MemorySizeOptions = MemorySizeOptions.Always; options.RipRelativeAddresses = true;
options.BranchLeadingZeros = false; options.ShowBranchSize = false; options.DisplacementLeadingZeros = false;

uint ranges = At(optional + 112 + 24), length = At(optional + 116 + 24);
var functions = new List<object>();
var text = new StringOutput();
long steps = 0, bytes = 0;
for (uint k = 0; k < length; k += 12) {
    int o = Raw(ranges + k);
    uint start = At(o), end = At(o + 4);
    var code = new StringBuilder("code\nentry  \n");
    var decoder = Iced.Intel.Decoder.Create(64, new ByteArrayCodeReader(file, Raw(start), (int)(end - start)));
    decoder.IP = 0;
    while (decoder.IP < end - start) {
        decoder.Decode(out var step);
        if (step.IsInvalid) { code.Append("  bad\n"); break; }
        formatter.Format(step, text);
        var said = text.ToStringAndReset();
        if (step.IsCallNear) { said = $"call f{start + (long)step.NearBranchTarget:x}"; }
        else if (step.IsJccShortOrNear || step.IsJmpShortOrNear) { said = $"{said.Split(' ')[0]} 0x{step.NearBranchTarget:x}"; }
        steps++;
        // As `puckc ask --code` lists them, so that parse.js reads both.
        code.Append($"  {step.IP:x4}  {said}  1 cycles  1 uop\n");
    }
    bytes += end - start;
    functions.Add(new { name = $"f{start:x}", size = end - start, code = code.ToString() });
}
Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(args[1]))!);
File.WriteAllText(args[1], JsonSerializer.Serialize(functions));
Console.WriteLine($"{functions.Count} functions, {steps} steps, {bytes} bytes");
