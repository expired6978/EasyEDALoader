using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Principal;
using System.Windows.Forms;

namespace EasyEdaLoaderPlusSetup {
  /// <summary>
  /// A small, single-window installer in the style of Altium's own extension installers:
  /// pick the Altium installation(s), click Install, restart Altium.
  /// </summary>
  public sealed class SetupForm : Form {
    private static readonly Color Accent = Color.FromArgb(21, 101, 192);

    private readonly CheckedListBox _installs = new CheckedListBox {
      Dock = DockStyle.Fill,
      CheckOnClick = true,
      BorderStyle = BorderStyle.FixedSingle,
      IntegralHeight = false,
    };
    private readonly Label _status = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Button _install = new Button { Text = "Install", Width = 100, Height = 30 };
    private readonly Button _uninstall = new Button { Text = "Uninstall", Width = 100, Height = 30 };
    private readonly Button _close = new Button { Text = "Close", Width = 100, Height = 30 };
    private readonly string _version;
    private readonly bool _quietInstall;

    public SetupForm(bool quietInstall) {
      _quietInstall = quietInstall;
      _version = Assembly.GetExecutingAssembly().GetName().Version.ToString(3);

      Text = "EasyEDA Loader+ Setup";
      Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
      Font = new Font("Segoe UI", 9F);
      FormBorderStyle = FormBorderStyle.FixedDialog;
      MaximizeBox = false;
      MinimizeBox = false;
      StartPosition = FormStartPosition.CenterScreen;
      ClientSize = new Size(560, 400);
      AutoScaleMode = AutoScaleMode.Dpi;
      BackColor = Color.White;
      CancelButton = _close;
      AcceptButton = _install;

      Controls.Add(BuildBody());
      Controls.Add(BuildButtons());
      Controls.Add(BuildHeader());

      _install.Click += (s, e) => Run(install: true);
      _uninstall.Click += (s, e) => Run(install: false);
      _close.Click += (s, e) => Close();
      _installs.ItemCheck += (s, e) => BeginInvoke(new Action(UpdateButtons));
      Shown += (s, e) => {
        LoadInstallations();
        if (_quietInstall && _install.Enabled) {
          Run(install: true);
        }
      };
    }

    private Control BuildHeader() {
      var header = new Panel { Dock = DockStyle.Top, Height = 84, BackColor = Accent };
      var icon = new PictureBox {
        Image = Icon.ToBitmap(),
        SizeMode = PictureBoxSizeMode.Zoom,
        Size = new Size(48, 48),
        Location = new Point(18, 18),
      };
      var title = new Label {
        Text = "EasyEDA Loader+",
        ForeColor = Color.White,
        Font = new Font("Segoe UI Semibold", 15F),
        AutoSize = true,
        Location = new Point(78, 14),
      };
      var subtitle = new Label {
        Text = $"Version {_version}  ·  JLCPCB / LCSC parts for Altium Designer",
        ForeColor = Color.FromArgb(220, 232, 248),
        AutoSize = true,
        Location = new Point(81, 48),
      };
      header.Controls.Add(icon);
      header.Controls.Add(title);
      header.Controls.Add(subtitle);
      return header;
    }

    private Control BuildBody() {
      var body = new TableLayoutPanel {
        Dock = DockStyle.Fill,
        Padding = new Padding(18, 14, 18, 6),
        ColumnCount = 1,
        RowCount = 4,
      };
      body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
      body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
      body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
      body.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
      body.Controls.Add(new Label {
        AutoSize = true,
        MaximumSize = new Size(520, 0),
        Margin = new Padding(0, 0, 0, 8),
        Text = "Adds the \"EasyEDA Loader+\" command to Altium Designer. It installs next to the original " +
               "EasyEDA Loader and keeps its own library (Documents\\AltiumEEPlus), so both can be used.\n\n" +
               "Install into:",
      });
      body.Controls.Add(_installs);
      body.Controls.Add(new Label {
        AutoSize = true,
        MaximumSize = new Size(520, 0),
        ForeColor = Color.DimGray,
        Margin = new Padding(0, 8, 0, 0),
        Text = "Restart Altium Designer after installing. Nothing outside the Altium extensions folder is changed.",
      });
      body.Controls.Add(_status);
      return body;
    }

    private Control BuildButtons() {
      var bar = new FlowLayoutPanel {
        Dock = DockStyle.Bottom,
        Height = 52,
        FlowDirection = FlowDirection.RightToLeft,
        Padding = new Padding(12, 10, 12, 10),
        BackColor = Color.FromArgb(243, 243, 243),
      };
      bar.Controls.Add(_close);
      bar.Controls.Add(_install);
      bar.Controls.Add(_uninstall);
      return bar;
    }

    private void LoadInstallations() {
      _installs.Items.Clear();
      List<AltiumInstallation> found;
      try {
        found = AltiumInstallation.FindAll();
      } catch (Exception ex) {
        SetStatus("Could not look for Altium Designer: " + ex.Message, error: true);
        found = new List<AltiumInstallation>();
      }
      foreach (var install in found) {
        _installs.Items.Add(install, true);
      }
      if (found.Count == 0) {
        SetStatus("No Altium Designer installation was found on this computer.", error: true);
      } else if (AltiumInstallation.AltiumIsRunning()) {
        SetStatus("Altium Designer is running. You can install now and restart Altium afterwards.", error: false);
      } else {
        SetStatus("Ready to install.", error: false);
      }
      UpdateButtons();
    }

    private void UpdateButtons() {
      var selected = _installs.CheckedItems.Cast<AltiumInstallation>().ToList();
      _install.Enabled = selected.Count > 0;
      _uninstall.Enabled = selected.Any(i => i.IsInstalled);
      _install.Text = selected.Any(i => i.IsInstalled) ? "Reinstall" : "Install";
    }

    private void SetStatus(string text, bool error) {
      _status.Text = text;
      _status.ForeColor = error ? Color.Firebrick : Color.FromArgb(40, 40, 40);
    }

    private void Run(bool install) {
      var targets = _installs.CheckedItems.Cast<AltiumInstallation>().ToList();
      if (targets.Count == 0) {
        return;
      }
      if (!install && MessageBox.Show(this, "Remove EasyEDA Loader+ from the selected Altium installation(s)?\n\n" +
                                            "Your libraries in Documents\\AltiumEEPlus are kept.",
                                      Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) {
        return;
      }

      UseWaitCursor = true;
      _install.Enabled = _uninstall.Enabled = false;
      try {
        var payload = install ? Payload.Read() : null;
        foreach (var target in targets) {
          SetStatus((install ? "Installing into " : "Removing from ") + target.DisplayName + "…", error: false);
          Refresh();
          if (install) {
            target.Install(payload, _version);
          } else {
            target.Uninstall();
          }
        }
        LoadInstallations();
        string restart = AltiumInstallation.AltiumIsRunning()
            ? "Restart Altium Designer to load the change."
            : "Start Altium Designer to use it.";
        SetStatus(install ? "Installed. " + restart : "Removed. " + restart, error: false);
        if (install) {
          MessageBox.Show(this,
              "EasyEDA Loader+ is installed.\n\n" + restart + "\n\nYou will find it in the schematic menu bar " +
              "and under File and Tools as \"EasyEDA Loader+\".",
              Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
          if (_quietInstall) {
            Close();
          }
        }
      } catch (UnauthorizedAccessException) when (!IsElevated()) {
        if (RestartElevated(install)) {
          Close();
        } else {
          SetStatus("Windows did not allow writing to the Altium folder.", error: true);
        }
      } catch (Exception ex) {
        SetStatus("Failed: " + ex.Message, error: true);
        MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
      } finally {
        UseWaitCursor = false;
        UpdateButtons();
      }
    }

    private static bool IsElevated() {
      using (var identity = WindowsIdentity.GetCurrent()) {
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
      }
    }

    /// <summary>Some machines lock down ProgramData; ask Windows for permission once and retry.</summary>
    private static bool RestartElevated(bool install) {
      try {
        Process.Start(new ProcessStartInfo(Application.ExecutablePath, install ? "/install" : "") {
          UseShellExecute = true,
          Verb = "runas",
        });
        return true;
      } catch (Win32Exception) {
        return false;  // The user declined the UAC prompt.
      }
    }
  }

  /// <summary>Plugin files embedded in the installer under the "payload/" resource prefix.</summary>
  internal static class Payload {
    private const string Prefix = "payload/";

    public static Dictionary<string, byte[]> Read() {
      var assembly = Assembly.GetExecutingAssembly();
      var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
      foreach (string name in assembly.GetManifestResourceNames().Where(n => n.StartsWith(Prefix))) {
        using (var stream = assembly.GetManifestResourceStream(name))
        using (var memory = new MemoryStream()) {
          stream.CopyTo(memory);
          files[name.Substring(Prefix.Length)] = memory.ToArray();
        }
      }
      if (files.Count == 0) {
        throw new InvalidOperationException("This installer does not contain the plugin files.");
      }
      return files;
    }
  }

  internal static class Program {
    [STAThread]
    private static void Main(string[] args) {
      Application.EnableVisualStyles();
      Application.SetCompatibleTextRenderingDefault(false);
      bool quiet = args.Any(a => string.Equals(a, "/install", StringComparison.OrdinalIgnoreCase));
      Application.Run(new SetupForm(quiet));
    }
  }
}
