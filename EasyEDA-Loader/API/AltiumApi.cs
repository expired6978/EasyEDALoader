using System;
using System.Collections.Generic;
using DXP;
using EDP;
using PCB;
using SCH;

namespace EasyEDA_Loader {
  public class AltiumApi {
    internal static class GlobalVars {
      private static IWorkspace _workspace = null;
      private static IPCB_ServerInterface _pcbServer = null;
      private static ISch_ServerInterface _schServer = null;
      private static Dictionary<string, string> _documentKindExtensions = new Dictionary<string, string>();

      public static IClient Client {
        get => DXP.GlobalVars.Client;
        set => DXP.GlobalVars.Client = value;
      }

      public static IWorkspace Workspace {
        get {
          if (_workspace == null) {
            _workspace = DXP.GlobalVars.DXPWorkSpace as IWorkspace;
          }

          return _workspace;
        }
      }

      public static IPCB_ServerInterface PCBServer {
        get {
          if (_pcbServer == null) {
            Client.StartServer("PCB");
            _pcbServer = Client.GetServerModuleByName("PCB") as IPCB_ServerInterface;
            if (_pcbServer == null) {
              throw new Exception("Cannot instantiate PCB server.");
            }
          }
          return _pcbServer;
        }
      }

      public static ISch_ServerInterface SCHServer {
        get {
          if (_schServer == null) {
            Client.StartServer("SCH");
            _schServer = Client.GetServerModuleByName("SCH") as ISch_ServerInterface;
            if (_schServer == null) {
              throw new Exception("Cannot instantiate SCH server.");
            }
          }
          return _schServer;
        }
      }

      public static IClientAPI_Interface ClientAPI => Client == null ? null : Client.GetClientAPI();

      public static string DocumentKindExtension(string documentKind) {
        if (string.IsNullOrEmpty(documentKind)) {
          return string.Empty;
        }

        string extensionForDocumentKind;
        if (!_documentKindExtensions.TryGetValue(documentKind, out extensionForDocumentKind)) {
          extensionForDocumentKind = Client.GetDefaultExtensionForDocumentKind(documentKind);
          _documentKindExtensions.Add(documentKind, extensionForDocumentKind);
        }
        return extensionForDocumentKind;
      }
    }

    public static int MmToCoord(double value) {
      return EDP.Utils.MMsToCoord(value);
    }

    public static double CoordToMm(int value) {
      return EDP.Utils.CoordToMMs(value);
    }

    public static int MilsToCoord(double value) {
      return EDP.Utils.MilsToCoord(value);
    }
  }
}
