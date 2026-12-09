using System.Collections.Generic;
namespace EasyEDA_Loader {
  public class EeSymbolShape {}
  public class EeSymbolPinSettings { public string SpicePinNumber; public double PosX, PosY; }
  public class EeSymbolPinName { public string Text; }
  public class EeSymbolPin : EeSymbolShape { public EeSymbolPinSettings Settings = new(); public EeSymbolPinName Name = new(); public EeSymbolPinName Designator = new(); }
  public class EeSymbolPolyline : EeSymbolShape { public string Points; }
  public class SymbolParameters { public string SubpartNo; }
  public class SymbolHead { public SymbolParameters Parameters = new(); }
  public class SymbolData { public List<EeSymbolShape> Shapes = new(); public SymbolHead Head = new(); }
  public class SubPart { public SymbolData Symbol; }
  public class ComponentInfo { public SymbolData Symbol; public List<SubPart> SubParts; }
  public class EeFootprintShape {}
  public class EeFootprintPad : EeFootprintShape { public string Number; }
  public class FootprintData { public List<EeFootprintShape> Shapes = new(); }
}
