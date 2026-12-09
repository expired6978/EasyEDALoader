using EasyEDA_Loader; using System; using System.Linq; using System.Collections.Generic;
SymbolData Sym(string pins, params string[] polylines) { var s = new SymbolData(); foreach (var p in pins.Split(' ')) { var kv = p.Split('='); s.Shapes.Add(new EeSymbolPin { Settings = { SpicePinNumber = kv[0] }, Name = { Text = kv[1] } }); } foreach (var pl in polylines) s.Shapes.Add(new EeSymbolPolyline { Points = pl }); return s; }
FootprintData Fp(string pads) { var f = new FootprintData(); foreach (var p in pads.Split(',')) f.Shapes.Add(new EeFootprintPad { Number = p }); return f; }
PartFacts Mos(string number, string desc = "") { var f = new PartFacts { Category = "Transistors/Thyristors", SubCategory = "MOSFETs", Mpn = "X", Package = "SOT-23", Description = desc }; f.Attributes["Number"] = number; f.Attributes["Drain to Source Voltage"] = "30V"; f.Attributes["Current - Continuous Drain(Id)"] = "5.8A"; return f; }
void T(string label, PartFacts facts, string pins, string pads) {
  var n = PartClassifier.Name(facts);
  var r = PinAssigner.Build(n, pins.Split('|').Select(x => Sym(x)).ToList(), Fp(pads));
  Console.WriteLine($"{label,-34} {n.DesignItemId,-40} tpl={n.TemplateName ?? "-",-16} ch={n.Channels} -> {(r.Assignment?.Format() ?? "FALLBACK")}  {(r.Problem != null ? "[" + r.Problem + "]" : "")}  multi={string.Join("|", r.Assignment?.MultiPadGroups.Select(g => string.Join(",", g)) ?? new string[0])}");
}
// Real EasyEDA pin data pulled from easyeda.com
T("AO3400A SOT-23 (C20917)", Mos("1 N-channel"), "3=D 1=G 2=S", "1,2,3");
T("AO3400A-MS (C19632011)", Mos("1 N-channel"), "3=D 2=G 1=S", "1,2,3");
T("AO3401A P (C15127)", Mos("1 P-Channel"), "3=D 1=G 2=S", "2,3,1");
T("HKTG150N03 PDFN5x6 (C5364298)", Mos("1 N-channel"), "9=D 8=D 7=D 6=D 5=D 4=G 3=S 2=S 1=S", "9,5,6,7,8,1,2,3,4");
T("100N03DF PDFN3x3 (C49353146)", Mos("1 N-channel"), "5=D 4=G 1=S 2=S 3=S 6=D", "4,3,2,1,5,6");
T("FS8205A dual (C2830320)", Mos("2 N-Channel"), "1=S1 2=D1/D2 3=S2 4=G2 5=D1/D2 6=G1", "3,2,1,6,5,4");
T("AP2003 N+P (C2849575)", Mos("1 N-Channel + 1 P-Channel"), "1=G1 2=S2 3=G2 4=D2 5=S1 6=D1", "3,2,1,6,5,4");
T("30N06 TO-252 (C369599)", Mos("1 N-channel"), "2=D 1=G 3=S", "1,3,2");
T("Kelvin TO-247-4 (synthetic)", Mos("1 N-channel"), "1=D 2=S 3=KS 4=G", "1,2,3,4");
T("Pins named by number (synthetic)", Mos("1 N-channel"), "1=1 2=2 3=3", "1,2,3");
T("Pad 9 missing in symbol (synth)", Mos("1 N-channel"), "8=D 7=D 6=D 5=D 4=G 3=S 2=S 1=S", "1,2,3,4,5,6,7,8,9");
T("Symbol pad not in footprint (syn)", Mos("1 N-channel"), "3=D 1=G 2=S", "1,2");
T("Unknown channel type (synthetic)", Mos(""), "3=D 1=G 2=S", "1,2,3");
T("Dual common drain 'D' (synthetic)", Mos("2 P-Channel"), "1=S1 2=G1 3=S2 4=G2 5=D 6=D", "1,2,3,4,5,6");
// Two-terminal families
var diode = new PartFacts { Category = "Diodes", SubCategory = "Schottky Diodes", Mpn = "SS34" };
T("SS34 SMA", diode, "1=K 2=A", "1,2");
T("SAFETY 3-pad diode (2 x K)", diode, "1=K 2=A 3=K", "1,2,3");
T("SAFETY common-cathode A,A,K", diode, "1=A 2=A 3=K", "1,2,3");
T("Diode unnamed pins", diode, "1=1 2=2", "1,2");
T("Diode K/A only one name", diode, "1=K 2=2", "1,2");
PartFacts Tvs(string pol) { var f = new PartFacts { Category = "Circuit Protection", SubCategory = "TVS Diodes", Mpn = "SMAJ5.0" }; if (pol != null) f.Attributes["Polarity"] = pol; f.Attributes["Reverse Stand-Off Voltage (Vrwm)"] = "5V"; return f; }
T("TVS uni named", Tvs("Unidirectional"), "1=K 2=A", "1,2");
T("SAFETY TVS uni unnamed", Tvs("Unidirectional"), "1=1 2=2", "1,2");
T("TVS bidirectional", Tvs("Bidirectional"), "1=1 2=2", "1,2");
T("TVS polarity unknown", Tvs(null), "1=K 2=A", "1,2");
var mlcc = new PartFacts { Category = "Capacitors", SubCategory = "Multilayer Ceramic Capacitors MLCC - SMD/SMT", Mpn = "C" };
T("MLCC", mlcc, "1=1 2=2", "1,2");
T("SAFETY 'MLCC' with +/- names", mlcc, "1=+ 2=-", "1,2");
var depl = Mos("1 N-channel", "Depletion mode MOSFET"); 
T("Depletion MOSFET", depl, "3=D 1=G 2=S", "1,2,3");
var tant = new PartFacts { Category = "Capacitors", SubCategory = "Tantalum Capacitors", Mpn = "T" };
T("Tantalum +/-", tant, "1=+ 2=-", "1,2");
T("Tantalum no names, no mark", tant, "1=1 2=2", "1,2");
T("SAFETY tantalum + and +", tant, "1=+ 2=+", "1,2");
var res = new PartFacts { Category = "Resistors", SubCategory = "Chip Resistor - Surface Mount", Mpn = "R" };
T("Resistor", res, "2=2 1=1", "1,2");
// Round-trip of the stored map
var rt = PinAssignment.Parse("1:G=6;1:S=1;1:D=2,5;2:G=4;2:S=3;2:D=2,5");
Console.WriteLine("roundtrip: " + rt.Format() + " parts=" + rt.PartCount + " old=" + PinAssignment.Parse("A=2;K=1").Format());
// "+" mark tests: two pins at x=0 and x=40, mark near pin 1, ambiguous mark in the middle, two marks.
SymbolData PlusSym(double markX) { var s = new SymbolData(); s.Shapes.Add(new EeSymbolPin { Settings = { SpicePinNumber = "1", PosX = 0, PosY = 0 }, Name = { Text = "1" } }); s.Shapes.Add(new EeSymbolPin { Settings = { SpicePinNumber = "2", PosX = 40, PosY = 0 }, Name = { Text = "2" } }); s.Shapes.Add(new EeSymbolPolyline { Points = $"{markX - 2} 5 {markX + 2} 5" }); s.Shapes.Add(new EeSymbolPolyline { Points = $"{markX} 3 {markX} 7" }); return s; }
foreach (var (label, x) in new[] { ("plus near pin 1", 6.0), ("plus near pin 2", 34.0), ("SAFETY plus in middle", 20.0) }) {
  var n = PartClassifier.Name(tant);
  var r = PinAssigner.Build(n, new List<SymbolData> { PlusSym(x) }, Fp("1,2"));
  Console.WriteLine($"{label,-34} -> {(r.Assignment?.Format() ?? "FALLBACK")} {(r.Problem != null ? "[" + r.Problem + "]" : "")}");
}
foreach (var mpn in new[] { "BSS126H6327", "LBSS139LT1G", "BSS139", "AO3400A", "2N7002", "DN2540N5-G", "BSS138" }) {
  var f = Mos("1 N-channel"); f.Mpn = mpn;
  Console.WriteLine($"{mpn,-14} template={PartClassifier.Name(f).TemplateName ?? "- (EasyEDA symbol)"}");
}

// Multi-part EasyEDA symbols: "|" separates sub-parts.
T("APM4953 sub-parts (C5224316)", Mos("2 P-Channel"), "1=S 2=G 7=D 8=D|3=S 4=G 5=D 6=D", "1,2,3,4,5,6,7,8");
T("Sub-parts numbered G1.. (synth)", Mos("2 N-Channel"), "1=S1 2=G1 7=D1 8=D1|3=S2 4=G2 5=D2 6=D2", "1,2,3,4,5,6,7,8");
T("SAFETY sub-part digit mismatch", Mos("2 N-Channel"), "1=S2 2=G2 7=D2 8=D2|3=S1 4=G1 5=D1 6=D1", "1,2,3,4,5,6,7,8");
T("SAFETY sub-parts but single MOSFET", Mos("1 N-Channel"), "1=S 2=G 3=D|4=S 5=G 6=D", "1,2,3,4,5,6");
T("SAFETY sub-parts resistor", res, "1=1|2=2", "1,2");
T("SAFETY single 'G/S' on one pad", Mos("1 N-Channel"), "1=G/S 2=D 3=S", "1,2,3");
T("SAFETY single G and S same pad", Mos("1 N-Channel"), "1=G 1=S 2=D", "1,2");
T("Half bridge S1/D2 shared (synth)", Mos("2 N-Channel"), "1=D1 2=G1 3=S1/D2 4=G2 5=S2", "1,2,3,4,5");
T("NC pin ignored (synth)", Mos("1 N-Channel"), "1=G 2=S 3=D 4=NC", "1,2,3,4");
// SymbolParts.Of
SymbolData S(string pins, string no = null) { var s = pins == "" ? new SymbolData() : Sym(pins); s.Head.Parameters.SubpartNo = no; return s; }
void P(string label, ComponentInfo c) {
  try { var parts = SymbolParts.Of(c); Console.WriteLine($"{label,-34} parts={parts.Count} pins={string.Join(" | ", parts.Select(p => string.Join(",", SymbolParts.Pins(p).Select(x => x.Settings.SpicePinNumber))))}"); }
  catch (InvalidOperationException e) { Console.WriteLine($"{label,-34} REFUSED: {e.Message}"); }
}
P("single", new ComponentInfo { Symbol = S("1=A 2=K") });
P("SAFETY no pins at all", new ComponentInfo { Symbol = S("") });
P("SAFETY null symbol", new ComponentInfo { });
P("shell + 2 sub-parts", new ComponentInfo { Symbol = S(""), SubParts = new() { new SubPart { Symbol = S("1=S 2=G", "1") }, new SubPart { Symbol = S("3=S 4=G", "2") } } });
P("sub-parts out of order", new ComponentInfo { Symbol = S(""), SubParts = new() { new SubPart { Symbol = S("3=S 4=G", "2") }, new SubPart { Symbol = S("1=S 2=G", "1") } } });
P("sub-parts duplicate numbers", new ComponentInfo { Symbol = S(""), SubParts = new() { new SubPart { Symbol = S("3=S 4=G", "1") }, new SubPart { Symbol = S("1=S 2=G", "1") } } });
P("pinless sub-part dropped", new ComponentInfo { Symbol = S(""), SubParts = new() { new SubPart { Symbol = S("", "1") }, new SubPart { Symbol = S("1=S 2=G", "2") } } });
P("SAFETY main + sub-parts both pins", new ComponentInfo { Symbol = S("1=A"), SubParts = new() { new SubPart { Symbol = S("1=S", "1") } } });
P("SAFETY sub-parts all pinless", new ComponentInfo { Symbol = S(""), SubParts = new() { new SubPart { Symbol = S("", "1") } } });
var mism = S("1=A 2=K"); ((EeSymbolPin)mism.Shapes[0]).Designator.Text = "2";
P("SAFETY number vs label differ", new ComponentInfo { Symbol = mism });
var same = S("1=A 2=K"); ((EeSymbolPin)same.Shapes[0]).Designator.Text = "1";
P("number and label agree", new ComponentInfo { Symbol = same });
var nonum = S("1=A 2=K"); ((EeSymbolPin)nonum.Shapes[1]).Settings.SpicePinNumber = " ";
P("SAFETY pin without number", new ComponentInfo { Symbol = nonum });
