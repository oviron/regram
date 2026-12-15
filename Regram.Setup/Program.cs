// Copyright Regram contributors. Distributed under the GNU GPL v3.0.
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Regram.Setup;

internal static class Program
{
    private const string BundleName = "Regram.msixbundle";
    private const string CertificateName = "Regram.cer";

    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new SetupDialog());
    }

    public static async Task InstallAsync(Action<string, int> report)
    {
        string folder = Path.Combine(Path.GetTempPath(), $"RegramSetup_{Guid.NewGuid():N}");
        string bundlePath = Path.Combine(folder, BundleName);
        Directory.CreateDirectory(folder);
        try
        {
            report("Unpacking Regram…", 10);
            var assembly = typeof(Program).Assembly;
            using (var bundle = assembly.GetManifestResourceStream(BundleName)
                ?? throw new InvalidOperationException("The installer is missing Regram.msixbundle. Download the full setup file from GitHub Releases."))
            {
                await using var output = new FileStream(bundlePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                await bundle.CopyToAsync(output);
            }

            using (var certificate = assembly.GetManifestResourceStream(CertificateName))
            {
                if (certificate != null)
                {
                    report("Checking the signing certificate…", 40);
                    await Task.Run(() => TrustCertificate(certificate, Path.Combine(folder, CertificateName)));
                }
            }

            report("Installing the Windows app package…", 65);
            await InstallPackageAsync(bundlePath);
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A locked temporary file should not obscure the deployment result.
                Debug.WriteLine(ex);
            }
        }
    }

    private static void TrustCertificate(Stream resource, string path)
    {
        using var buffer = new MemoryStream();
        resource.CopyTo(buffer);
        byte[] bytes = buffer.ToArray();
        File.WriteAllBytes(path, bytes);

        // Trust only the embedded bytes, even if the temporary copy changes.
        using var certificate = X509CertificateLoader.LoadCertificate(bytes);
        using var store = new X509Store(StoreName.TrustedPeople, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadWrite);
        if (store.Certificates.Find(X509FindType.FindByThumbprint, certificate.Thumbprint, validOnly: false).Count == 0)
        {
            store.Add(certificate);
        }
    }

    private static async Task InstallPackageAsync(string path)
    {
        var start = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8,
            ArgumentList =
            {
                "-NoProfile", "-ExecutionPolicy", "Bypass", "-Command",
                """
                [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
                $ErrorActionPreference = 'Stop'
                try {
                    Add-AppxPackage -Path $env:REGRAM_SETUP_BUNDLE -ForceApplicationShutdown
                } catch {
                    [Console]::Error.WriteLine($_.Exception.Message)
                    exit 1
                }
                """
            }
        };
        // Keep spaces and quotes in the user's TEMP path out of the command text.
        start.Environment["REGRAM_SETUP_BUNDLE"] = path;
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Windows PowerShell could not start.");
        string error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"Add-AppxPackage failed (exit code {process.ExitCode}).\n\n{error.Trim()}");
        }
    }
}

internal sealed class SetupDialog : Form
{
    private readonly Label _status = new() { AutoSize = true, Location = new Point(28, 76) };
    private readonly Panel _fill = new() { Dock = DockStyle.Left, Width = 0, BackColor = Color.FromArgb(0x4C, 0x8A, 0xD9) };
    private readonly Panel _track = new() { Location = new Point(30, 112), Size = new Size(360, 6), BackColor = Color.FromArgb(51, 63, 78) };

    public SetupDialog()
    {
        Text = "Regram Setup";
        BackColor = Color.FromArgb(0x1A, 0x20, 0x28);
        ForeColor = Color.White;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        ControlBox = false;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(420, 150);
        Controls.Add(new Label
        {
            AutoSize = true,
            Font = new Font("Segoe UI", 16, FontStyle.Bold),
            Location = new Point(25, 25),
            Text = "Installing Regram"
        });
        Controls.Add(_status);
        _track.Controls.Add(_fill);
        Controls.Add(_track);
    }

    private void Report(string status, int percent)
    {
        _status.Text = status;
        _fill.Width = _track.ClientSize.Width * percent / 100;
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        bool installed = false;
        try
        {
            await Program.InstallAsync(Report);
            installed = true;
            Report("Opening Regram…", 100);
            Refresh();
            Process.Start(new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                Arguments = @"shell:AppsFolder\38833FF26BA1D.Regram_g9c9v27vpyspw!App",
                UseShellExecute = false
            })?.Dispose();
        }
        catch (Exception ex)
        {
            Environment.ExitCode = 1;
            string message = installed
                ? "Regram was installed but could not start. Open it from the Start menu."
                : "Regram installation failed.";
            MessageBox.Show(this, $"{message}\n\n{ex.Message}", Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            Close();
        }
    }
}
