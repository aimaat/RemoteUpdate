using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management.Automation.Runspaces;
using System.Management.Automation;
using System.Security;
using System.Net;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Threading;
using System.Windows.Controls;
using System.Xml;

namespace RemoteUpdate
{
    class Tasks
    {
        private static readonly object LogSync = new object();

        private sealed class PbkdfAlgorithmHandle : Microsoft.Win32.SafeHandles.SafeHandleZeroOrMinusOneIsInvalid
        {
            private PbkdfAlgorithmHandle() : base(true) { }

            protected override bool ReleaseHandle()
            {
                return NativeMethods.BCryptCloseAlgorithmProvider(handle, 0) == 0;
            }
        }

        private static class NativeMethods
        {
            [System.Runtime.InteropServices.DllImport("bcrypt.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
            internal static extern int BCryptOpenAlgorithmProvider(out PbkdfAlgorithmHandle algorithm, string algorithmId, string implementation, uint flags);

            [System.Runtime.InteropServices.DllImport("bcrypt.dll")]
            internal static extern int BCryptDeriveKeyPBKDF2(PbkdfAlgorithmHandle algorithm,
                [System.Runtime.InteropServices.In] byte[] password, int passwordSize,
                [System.Runtime.InteropServices.In] byte[] salt, int saltSize, ulong iterations,
                [System.Runtime.InteropServices.Out] byte[] derivedKey, int derivedKeySize, uint flags);

            [System.Runtime.InteropServices.DllImport("bcrypt.dll")]
            internal static extern int BCryptCloseAlgorithmProvider(IntPtr algorithm, uint flags);
        }

        private static byte[] DerivePasswordKeys(string password, byte[] salt)
        {
            byte[] passwordBytes = Encoding.UTF8.GetBytes(password);
            try
            {
                try
                {
                    int status = NativeMethods.BCryptOpenAlgorithmProvider(out PbkdfAlgorithmHandle algorithm, "SHA512", null, 8);
                    using (algorithm)
                    {
                        if (status != 0) throw new CryptographicException(status);
                        byte[] derived = new byte[64];
                        status = NativeMethods.BCryptDeriveKeyPBKDF2(algorithm, passwordBytes, passwordBytes.Length,
                            salt, salt.Length, 220000, derived, derived.Length, 0);
                        if (status == 0) return derived;
                        Array.Clear(derived, 0, derived.Length);
                        throw new CryptographicException(status);
                    }
                }
                catch (DllNotFoundException)
                {
                    using (var derivation = new Rfc2898DeriveBytes(password, salt, 220000, HashAlgorithmName.SHA512))
                        return derivation.GetBytes(64);
                }
                catch (EntryPointNotFoundException)
                {
                    using (var derivation = new Rfc2898DeriveBytes(password, salt, 220000, HashAlgorithmName.SHA512))
                        return derivation.GetBytes(64);
                }
            }
            finally { Array.Clear(passwordBytes, 0, passwordBytes.Length); }
        }
        private static void PreparePowerShellProcess(ProcessStartInfo startInfo, string username, string password)
        {
            // Keep credentials out of the process command line; DPAPI binds the payload to this user.
            string script = startInfo.Arguments;
            string options = "-NoProfile ";
            if (script.StartsWith("-noexit ", StringComparison.OrdinalIgnoreCase))
            {
                options += "-NoExit ";
                script = script.Substring(8);
            }
            else if (script.StartsWith("-WindowStyle Hidden ", StringComparison.Ordinal))
            {
                options += "-WindowStyle Hidden ";
                script = script.Substring(20);
            }
            if (!string.IsNullOrEmpty(username) && !string.IsNullOrEmpty(password))
            {
                startInfo.EnvironmentVariables["REMOTEUPDATE_USER"] = username;
                byte[] bytes = Encoding.Unicode.GetBytes(password);
                try
                {
                    startInfo.EnvironmentVariables["REMOTEUPDATE_SECRET"] = Convert.ToBase64String(
                        ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser));
                }
                finally { Array.Clear(bytes, 0, bytes.Length); }
                script = "Add-Type -AssemblyName System.Security; $bytes = [Security.Cryptography.ProtectedData]::Unprotect([Convert]::FromBase64String($env:REMOTEUPDATE_SECRET), $null, [Security.Cryptography.DataProtectionScope]::CurrentUser); " +
                    "$secure = ConvertTo-SecureString ([Text.Encoding]::Unicode.GetString($bytes)) -AsPlainText -Force; [Array]::Clear($bytes, 0, $bytes.Length); " +
                    "$Cred = New-Object System.Management.Automation.PSCredential($env:REMOTEUPDATE_USER, $secure); Remove-Item Env:REMOTEUPDATE_USER, Env:REMOTEUPDATE_SECRET; " + script;
            }
            startInfo.Arguments = options + "-EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        }
        private static string QuotePowerShell(string value)
        {
            return "'" + System.Management.Automation.Language.CodeGeneration.EscapeSingleQuotedStringContent(value) + "'";
        }

        internal static void ConfigureRemotePipeline(Pipeline pipeline, string server, string username,
            string password, string script, string configuration = null)
        {
            var command = new Command("Invoke-Command");
            command.Parameters.Add("ComputerName", server);
            command.Parameters.Add("ScriptBlock", ScriptBlock.Create(script));
            command.Parameters.Add("ErrorAction", ActionPreference.Stop);
            if (!string.IsNullOrEmpty(configuration))
                command.Parameters.Add("ConfigurationName", configuration);
            if (!string.IsNullOrEmpty(username) && !string.IsNullOrEmpty(password))
            {
                using (var securePassword = new SecureString())
                {
                    foreach (char character in password) securePassword.AppendChar(character);
                    securePassword.MakeReadOnly();
                    command.Parameters.Add("Credential", new PSCredential(username, securePassword.Copy()));
                }
            }
            pipeline.Commands.Add(command);
        }

        public static string Encrypt(string clearText, string strServername, string EncryptionKey)
        {
            byte[] keyMaterial = null;
            byte[] clearBytes = null;
            try
            {
                if (string.IsNullOrEmpty(clearText)) return "";
                if (string.IsNullOrEmpty(strServername) || string.IsNullOrEmpty(EncryptionKey)) throw new CryptographicException();
                byte[] salt = new byte[16];
                byte[] iv = new byte[16];
                using (var random = RandomNumberGenerator.Create())
                {
                    random.GetBytes(salt);
                    random.GetBytes(iv);
                }
                keyMaterial = DerivePasswordKeys(EncryptionKey, salt);
                clearBytes = new UnicodeEncoding(false, false, true).GetBytes(clearText);
                byte[] encryptionKey = new byte[32];
                byte[] macKey = new byte[32];
                Buffer.BlockCopy(keyMaterial, 0, encryptionKey, 0, 32);
                Buffer.BlockCopy(keyMaterial, 32, macKey, 0, 32);
                try
                {
                    byte[] cipher;
                    using (var aes = Aes.Create())
                    {
                        aes.Key = encryptionKey;
                        aes.IV = iv;
                        using (var transform = aes.CreateEncryptor()) cipher = transform.TransformFinalBlock(clearBytes, 0, clearBytes.Length);
                    }
                    byte[] payload = new byte[1 + salt.Length + iv.Length + cipher.Length];
                    payload[0] = 1;
                    Buffer.BlockCopy(salt, 0, payload, 1, salt.Length);
                    Buffer.BlockCopy(iv, 0, payload, 17, iv.Length);
                    Buffer.BlockCopy(cipher, 0, payload, 33, cipher.Length);
                    byte[] tag = ComputePasswordTag(macKey, payload, strServername);
                    byte[] result = new byte[payload.Length + tag.Length];
                    Buffer.BlockCopy(payload, 0, result, 0, payload.Length);
                    Buffer.BlockCopy(tag, 0, result, payload.Length, tag.Length);
                    return "RU2:" + Convert.ToBase64String(result);
                }
                finally { Array.Clear(encryptionKey, 0, encryptionKey.Length); Array.Clear(macKey, 0, macKey.Length); }
            }
            catch (Exception ee) when (ee is CryptographicException || ee is ArgumentException || ee is InvalidOperationException)
            {
                WriteLogFile(2, "Could not encrypt server credentials: " + ee.Message);
                return "";
            }
            finally
            {
                if (keyMaterial != null) Array.Clear(keyMaterial, 0, keyMaterial.Length);
                if (clearBytes != null) Array.Clear(clearBytes, 0, clearBytes.Length);
            }
        }

        private static byte[] ComputePasswordTag(byte[] macKey, byte[] payload, string serverName)
        {
            byte[] serverBytes = Encoding.UTF8.GetBytes(serverName);
            using (var buffer = new MemoryStream())
            using (var writer = new BinaryWriter(buffer, Encoding.UTF8))
            {
                writer.Write(payload);
                writer.Write(serverBytes.Length);
                writer.Write(serverBytes);
                writer.Flush();
                using (var mac = new HMACSHA256(macKey)) return mac.ComputeHash(buffer.ToArray());
            }
        }

        public static string Decrypt(string cipherText, string strServername, string EncryptionKey)
        {
            if (string.IsNullOrEmpty(cipherText)) return "";
            byte[] keyMaterial = null;
            byte[] clearBytes = null;
            try
            {
                if (string.IsNullOrEmpty(strServername) || string.IsNullOrEmpty(EncryptionKey)) throw new CryptographicException();
                if (cipherText.StartsWith("RU2:", StringComparison.Ordinal))
                {
                    byte[] encoded = Convert.FromBase64String(cipherText.Substring(4));
                    if (encoded.Length < 81 || encoded[0] != 1 || (encoded.Length - 65) % 16 != 0)
                        throw new CryptographicException();
                    int payloadLength = encoded.Length - 32;
                    byte[] salt = new byte[16];
                    byte[] iv = new byte[16];
                    byte[] payload = new byte[payloadLength];
                    Buffer.BlockCopy(encoded, 1, salt, 0, 16);
                    Buffer.BlockCopy(encoded, 17, iv, 0, 16);
                    Buffer.BlockCopy(encoded, 0, payload, 0, payloadLength);
                    keyMaterial = DerivePasswordKeys(EncryptionKey, salt);
                    byte[] encryptionKey = new byte[32];
                    byte[] macKey = new byte[32];
                    Buffer.BlockCopy(keyMaterial, 0, encryptionKey, 0, 32);
                    Buffer.BlockCopy(keyMaterial, 32, macKey, 0, 32);
                    try
                    {
                        byte[] tag = ComputePasswordTag(macKey, payload, strServername);
                        int difference = 0;
                        for (int index = 0; index < tag.Length; index++) difference |= tag[index] ^ encoded[payloadLength + index];
                        if (difference != 0) throw new CryptographicException();
                        using (var aes = Aes.Create())
                        {
                            aes.Key = encryptionKey;
                            aes.IV = iv;
                            using (var transform = aes.CreateDecryptor())
                                clearBytes = transform.TransformFinalBlock(encoded, 33, payloadLength - 33);
                        }
                        return new UnicodeEncoding(false, false, true).GetString(clearBytes);
                    }
                    finally { Array.Clear(encryptionKey, 0, encryptionKey.Length); Array.Clear(macKey, 0, macKey.Length); }
                }
                if (System.Text.RegularExpressions.Regex.IsMatch(cipherText, @"^RU[0-9]+:")) throw new CryptographicException();
                string strSalt = strServername;
                cipherText = cipherText.Replace(" ", "+");
                byte[] cipherBytes = Convert.FromBase64String(cipherText);
                using (Aes encryptor = Aes.Create())
                {
                    while (strSalt.Length < 16)
                    {
                        strSalt += strSalt;
                    }
                    byte[] salt = Encoding.ASCII.GetBytes(strSalt);
                    byte[] legacyKey = null;
                    byte[] legacyIv = null;
                    try
                    {
                        using (var pdb = new Rfc2898DeriveBytes(EncryptionKey, salt, 1000, HashAlgorithmName.SHA512))
                        {
                            legacyKey = pdb.GetBytes(32);
                            legacyIv = pdb.GetBytes(16);
                        }
                        encryptor.Key = legacyKey;
                        encryptor.IV = legacyIv;
                        using (MemoryStream ms = new MemoryStream())
                        {
                            using (CryptoStream cs = new CryptoStream(ms, encryptor.CreateDecryptor(), CryptoStreamMode.Write))
                            {
                                cs.Write(cipherBytes, 0, cipherBytes.Length);
                            }
                            clearBytes = ms.ToArray();
                            cipherText = Encoding.Unicode.GetString(clearBytes);
                        }
                    }
                    finally
                    {
                        if (legacyKey != null) Array.Clear(legacyKey, 0, legacyKey.Length);
                        if (legacyIv != null) Array.Clear(legacyIv, 0, legacyIv.Length);
                    }
                }
                return cipherText;
            }
            catch (Exception ee) when (ee is CryptographicException || ee is ArgumentException || ee is FormatException)
            {
                WriteLogFile(2, "Could not decrypt server credentials: " + ee.Message);
                return "";
            }
            finally
            {
                if (keyMaterial != null) Array.Clear(keyMaterial, 0, keyMaterial.Length);
                if (clearBytes != null) Array.Clear(clearBytes, 0, clearBytes.Length);
            }
        }
        internal sealed class ConnectionTarget
        {
            internal readonly string Server, Address, Username, Password, Configuration;

            internal ConnectionTarget(System.Data.DataRow row, string configuration)
            {
                Server = row["Servername"].ToString();
                Address = row["IP"].ToString();
                Username = row["Username"].ToString();
                Password = row["Password"].ToString();
                Configuration = configuration;
            }

            internal bool Matches(System.Data.DataRow row)
            {
                return Address == row["IP"].ToString() && MatchesIdentity(row);
            }

            internal bool MatchesIdentity(System.Data.DataRow row)
            {
                return Server == row["Servername"].ToString() &&
                    Username == row["Username"].ToString() && Password == row["Password"].ToString();
            }
        }

        public static bool CheckPSConnection(ConnectionTarget target)
        {
            var sessionState = InitialSessionState.CreateDefault();
            bool returnValue;
            using (var psRunspace = RunspaceFactory.CreateRunspace(sessionState))
            {
                psRunspace.Open();
                Pipeline pipeline = psRunspace.CreatePipeline();
                string tmpUsername = target.Username;
                string tmpPassword = target.Password;
                string tmpServername = target.Server;

                ConfigureRemotePipeline(pipeline, tmpServername, tmpUsername, tmpPassword, "Get-WUApiVersion | Select-Object PSWindowsUpdate", target.Configuration);
                try
                {
                    var exResults = pipeline.Invoke();
                    if (!pipeline.HadErrors)
                    {
                        WriteLogFile(0, "Connection to " + tmpServername.ToUpper(Global.cultures) + " works");
                        returnValue = true;
                    }
                    else
                    {
                        WriteLogFile(1, "Connection to " + tmpServername.ToUpper(Global.cultures) + " is not working");
                        returnValue = false;
                    }
                }
                catch (RuntimeException ee)
                {
                    WriteLogFile(2, "Connection to " + tmpServername.ToUpper(Global.cultures) + " failed: " + ee.Message);
                    returnValue = false;
                }
            }
            return returnValue;
        }
        public static bool CreatePSConnectionPrerequisites(ConnectionTarget target, out string strFailureMessage)
        {
            // Check Credentials with a single Connection first
            if (!CheckPSConnectionPrerequisiteCredentials(target))
            {
                strFailureMessage = "Credentials";
                return false;
            }
            // Check if Package Provider NuGet is installed
            if (!CheckPSConnectionPrerequisiteProvider(target))
            {
                // Install Package Provider NuGet if not installed
                if (!CreatePSConnectionPrerequisiteProvider(target))
                {
                    strFailureMessage = "PackageProvider";
                    return false;
                }
            }
            // Check if Powershell Module PSWindowsUpdate is installed
            if (!CheckPSConnectionPrerequisiteModule(target))
            {
                // Install Powershell Module PSWindowsUpdate
                if (!CreatePSConnectionPrerequisiteModule(target))
                {
                    strFailureMessage = "PSWindowsUpdate";
                    return false;
                }
            }
            // Check if Powershell Module PSWindowsUpdate is installed
            if (!CheckPSConnectionPrerequisiteVirtualAccount(target))
            {
                // Install Powershell Module PSWindowsUpdate
                if (!CreatePSConnectionPrerequisiteVirtualAccount(target))
                {
                    strFailureMessage = "VirtualAccount";
                    return false;
                }
            }
            strFailureMessage = "OK";
            return true;
        }
        public static bool CheckPSConnectionPrerequisiteCredentials(ConnectionTarget target)
        {
            var sessionState = InitialSessionState.CreateDefault();
            bool returnValue = false;
            using (var psRunspace = RunspaceFactory.CreateRunspace(sessionState))
            {
                psRunspace.Open();
                Pipeline pipeline = psRunspace.CreatePipeline();
                string tmpUsername = target.Username;
                string tmpPassword = target.Password;
                string tmpServername = target.Server;
                ConfigureRemotePipeline(pipeline, tmpServername, tmpUsername, tmpPassword, "$null = $env:COMPUTERNAME");
                try
                {
                    var exResults = pipeline.Invoke();
                    if (!pipeline.HadErrors)
                    {
                        WriteLogFile(0, "Credentials respectively access rights are ok for " + tmpServername.ToUpper(Global.cultures));
                        returnValue = true;
                    }
                    else
                    {
                        WriteLogFile(1, "Wrong credentials or access rights for " + tmpServername.ToUpper(Global.cultures));
                        returnValue = false;
                    }
                }
                catch (RuntimeException ee)
                {
                    WriteLogFile(2, "Wrong credentials or access rights for " + tmpServername.ToUpper(Global.cultures) + ": " + ee.Message);
                    returnValue = false;
                }
            }
            return returnValue;
        }
        public static bool CheckPSConnectionPrerequisiteProvider(ConnectionTarget target)
        {
            var sessionState = InitialSessionState.CreateDefault();
            bool returnValue = false;
            using (var psRunspace = RunspaceFactory.CreateRunspace(sessionState))
            {
                psRunspace.Open();
                Pipeline pipeline = psRunspace.CreatePipeline();
                string tmpUsername = target.Username;
                string tmpPassword = target.Password;
                string tmpServername = target.Server;
                string tmpCommand = "Get-PackageProvider | Where {  $_.Name -eq 'NuGet' -and $_.Version -ge [version]('2.8.5.201') }";
                ConfigureRemotePipeline(pipeline, tmpServername, tmpUsername, tmpPassword, tmpCommand);
                try
                {
                    var exResults = pipeline.Invoke();
                    if (exResults.Count > 0)
                    {
                        WriteLogFile(0, "Package Provider NuGet is installed on " + tmpServername.ToUpper(Global.cultures));
                        returnValue = true;
                    }
                    else
                    {
                        WriteLogFile(1, "Package Provider NuGet is not installed on " + tmpServername.ToUpper(Global.cultures));
                        returnValue = false;
                    }
                }
                catch (RuntimeException ee)
                {
                    WriteLogFile(2, "Package Provider NuGet is not installed on " + tmpServername.ToUpper(Global.cultures) + ": " + ee.Message);
                    returnValue = false;
                }
            }
            return returnValue;
        }
        public static bool CreatePSConnectionPrerequisiteProvider(ConnectionTarget target)
        {
            var sessionState = InitialSessionState.CreateDefault();
            bool returnValue = false;
            using (var psRunspace = RunspaceFactory.CreateRunspace(sessionState))
            {
                psRunspace.Open();
                Pipeline pipeline = psRunspace.CreatePipeline();
                string tmpUsername = target.Username;
                string tmpPassword = target.Password;
                string tmpServername = target.Server;
                string tmpCommand = "[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12; Install-PackageProvider -Name NuGet -MinimumVersion 2.8.5.201 -Force";
                ConfigureRemotePipeline(pipeline, tmpServername, tmpUsername, tmpPassword, tmpCommand);
                try
                {
                    var exResults = pipeline.Invoke();
                    if (!pipeline.HadErrors)
                    {
                        WriteLogFile(0, "Package Provider NuGet got installed on " + tmpServername.ToUpper(Global.cultures));
                        returnValue = true;
                    }
                    else
                    {
                        WriteLogFile(1, "Package Provider NuGet could not be installed on " + tmpServername.ToUpper(Global.cultures));
                        returnValue = false;
                    }
                }
                catch (RuntimeException ee)
                {
                    WriteLogFile(2, "Package Provider NuGet could not be installed on " + tmpServername.ToUpper(Global.cultures) + ": " + ee.Message);
                    returnValue = false;
                }
            }
            return returnValue;
        }
        public static bool CheckPSConnectionPrerequisiteModule(ConnectionTarget target)
        {
            var sessionState = InitialSessionState.CreateDefault();
            bool returnValue = false;
            using (var psRunspace = RunspaceFactory.CreateRunspace(sessionState))
            {
                psRunspace.Open();
                Pipeline pipeline = psRunspace.CreatePipeline();
                string tmpUsername = target.Username;
                string tmpPassword = target.Password;
                string tmpServername = target.Server;
                string tmpCommand = "Get-Module -ListAvailable -Name PSWindowsUpdate  | Where { $_.Version -ge [version]('2.1.1.2') }";
                ConfigureRemotePipeline(pipeline, tmpServername, tmpUsername, tmpPassword, tmpCommand);
                try
                {
                    var exResults = pipeline.Invoke();
                    if (exResults.Count > 0)
                    {
                        WriteLogFile(0, "Module PSWindowsUpdate is installed on " + tmpServername.ToUpper(Global.cultures));
                        returnValue = true;
                    }
                    else
                    {
                        WriteLogFile(1, "Module PSWindowsUpdate is not installed on " + tmpServername.ToUpper(Global.cultures));
                        returnValue = false;
                    }
                }
                catch (RuntimeException ee)
                {
                    WriteLogFile(2, "Module PSWindowsUpdate is not installed on " + tmpServername.ToUpper(Global.cultures) + ": " + ee.Message);
                    returnValue = false;
                }
            }
            return returnValue;
        }
        public static bool CreatePSConnectionPrerequisiteModule(ConnectionTarget target)
        {
            var sessionState = InitialSessionState.CreateDefault();
            bool returnValue = false;
            using (var psRunspace = RunspaceFactory.CreateRunspace(sessionState))
            {
                psRunspace.Open();
                Pipeline pipeline = psRunspace.CreatePipeline();
                string tmpUsername = target.Username;
                string tmpPassword = target.Password;
                string tmpServername = target.Server;
                string tmpCommand = "[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12; Install-Module PSWindowsUpdate -MinimumVersion 2.1.1.2 -Force";
                ConfigureRemotePipeline(pipeline, tmpServername, tmpUsername, tmpPassword, tmpCommand);
                try
                {
                    var exResults = pipeline.Invoke();
                    if (!pipeline.HadErrors)
                    {
                        WriteLogFile(0, "Module PSWindowsUpdate got successfully installed on " + tmpServername.ToUpper(Global.cultures));
                        returnValue = true;
                    }
                    else
                    {
                        WriteLogFile(1, "Module PSWindowsUpdate could not be installed on " + tmpServername.ToUpper(Global.cultures));
                        returnValue = false;
                    }
                }
                catch (RuntimeException ee)
                {
                    WriteLogFile(2, "Module PSWindowsUpdate could not be installed on " + tmpServername.ToUpper(Global.cultures) + ": " + ee.Message);
                    returnValue = false;
                }
            }
            return returnValue;
        }
        public static bool CheckPSConnectionPrerequisiteVirtualAccount(ConnectionTarget target)
        {
            var sessionState = InitialSessionState.CreateDefault();
            bool returnValue = false;
            using (var psRunspace = RunspaceFactory.CreateRunspace(sessionState))
            {
                psRunspace.Open();
                Pipeline pipeline = psRunspace.CreatePipeline();
                string tmpUsername = target.Username;
                string tmpPassword = target.Password;
                string tmpServername = target.Server;
                string tmpVirtualAccount = target.Configuration;
                string tmpCommand = "Get-PSSessionConfiguration -Name " + QuotePowerShell(tmpVirtualAccount) + " -ErrorAction SilentlyContinue;";
                ConfigureRemotePipeline(pipeline, tmpServername, tmpUsername, tmpPassword, tmpCommand);
                try
                {
                    var exResults = pipeline.Invoke();
                    if (exResults.Count > 0)
                    {
                        WriteLogFile(0, "Powershell VirtualAccount \"" + tmpVirtualAccount + "\" exists on " + tmpServername.ToUpper(Global.cultures));
                        returnValue = true;
                    }
                    else
                    {
                        WriteLogFile(1, "Powershell VirtualAccount \"" + tmpVirtualAccount + "\" does not exist on " + tmpServername.ToUpper(Global.cultures));
                        returnValue = false;
                    }
                }
                catch (RuntimeException ee)
                {
                    WriteLogFile(2, "Powershell VirtualAccount \"" + tmpVirtualAccount + "\" does not exist on " + tmpServername.ToUpper(Global.cultures) + ": " + ee.Message);
                    returnValue = false;
                }
            }
            return returnValue;
        }
        public static bool CreatePSConnectionPrerequisiteVirtualAccount(ConnectionTarget target)
        {
            var sessionState = InitialSessionState.CreateDefault();
            bool returnValue = false;
            using (var psRunspace = RunspaceFactory.CreateRunspace(sessionState))
            {
                psRunspace.Open();
                Pipeline pipeline = psRunspace.CreatePipeline();
                string tmpUsername = target.Username;
                string tmpPassword = target.Password;
                string tmpServername = target.Server;
                string tmpVirtualAccount = target.Configuration;
                string path = QuotePowerShell(".\\" + tmpVirtualAccount + ".pssc");
                string tmpCommand = "New-PSSessionConfigurationFile -RunAsVirtualAccount -Path " + path +
                    " -ErrorAction Stop; Register-PSSessionConfiguration -Name " + QuotePowerShell(tmpVirtualAccount) +
                    " -Path " + path + " -Force -ErrorAction Stop;";
                ConfigureRemotePipeline(pipeline, tmpServername, tmpUsername, tmpPassword, tmpCommand);
                try
                {
                    var exResults = pipeline.Invoke();
                    WriteLogFile(0, "Powershell VirtualAccount \"" + tmpVirtualAccount + "\" was created on " + tmpServername.ToUpper(Global.cultures));
                    returnValue = true;
                }
                catch (RuntimeException ee)
                {
                    WriteLogFile(2, "Powershell VirtualAccount \"" + tmpVirtualAccount + "\" could not be created on " + tmpServername.ToUpper(Global.cultures) + ": " + ee.Message);
                    returnValue = false;
                }
            }
            return returnValue;
        }
        public static void OpenPowerShellScript(int line, Grid GridMainWindow, string strScriptBlock)
        {
            string strTmpServername = Global.TableRuntime.Rows[line]["Servername"].ToString().ToUpper(Global.cultures);
            string strTmpUsername = Global.TableRuntime.Rows[line]["Username"].ToString();
            string strTmpPassword = Global.TableRuntime.Rows[line]["Password"].ToString();
            string strTmpCredentials = "";
            ProcessStartInfo startInfo = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"));
            startInfo.UseShellExecute = false;
            if ((bool)GridMainWindow.Children.OfType<CheckBox>().Where(cb => cb.Name.Equals("CheckboxGUI_" + line.ToString(Global.cultures), StringComparison.Ordinal)).FirstOrDefault().IsChecked)
            {
                startInfo.Arguments = "-noexit ";
            }
            else
            {
                startInfo.Arguments = "-WindowStyle Hidden ";
            }
            startInfo.Arguments += "$pshost = get-host; $pswindow = $pshost.ui.rawui; $newsize = $pswindow.buffersize; $newsize.height = 10; $pswindow.windowsize = $newsize; "; //$pswindow.buffersize = $newsize;
            startInfo.Arguments += "$host.ui.RawUI.WindowTitle = " + QuotePowerShell(strTmpServername) + ";";
            if (strTmpUsername.Length != 0 && strTmpPassword.Length != 0)
            {
                strTmpCredentials = "-Credential $Cred ";
            }
            startInfo.EnvironmentVariables["REMOTEUPDATE_SCRIPT"] = strScriptBlock;
            startInfo.Arguments += "$remoteScript = [scriptblock]::Create([string]$env:REMOTEUPDATE_SCRIPT); Remove-Item Env:REMOTEUPDATE_SCRIPT -ErrorAction SilentlyContinue; " +
                "Invoke-Command " + strTmpCredentials + " -ComputerName " + QuotePowerShell(strTmpServername) + " -ScriptBlock $remoteScript";
            try
            {
                PreparePowerShellProcess(startInfo, strTmpUsername, strTmpPassword);
                using (Process.Start(startInfo))
                    WriteLogFile(0, "PowerShell started for " + strTmpServername);
            }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception || error is InvalidOperationException || error is CryptographicException)
            {
                WriteLogFile(2, "PowerShell could not start: " + error.Message);
                UpdateStatusGUI(line, "error", GridMainWindow);
            }
        }
        public static ProcessStartInfo CaptureUpdateOptions(int line, Grid GridMainWindow, ConnectionTarget target, bool deferReboot = false)
        {
            string strTmpServername = target.Server;
            string strTmpUsername = target.Username;
            string strTmpPassword = target.Password;
            string strTmpCredentials = "";
            string strTmpVirtualAccount = target.Configuration;
            ProcessStartInfo startInfo = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"));
            startInfo.UseShellExecute = false;


            if ((bool)GridMainWindow.Children.OfType<CheckBox>().Where(cb => cb.Name.Equals("CheckboxGUI_" + line.ToString(Global.cultures), StringComparison.Ordinal)).FirstOrDefault().IsChecked)
            {
                //startInfo.Arguments = "-noexit ";
            }
            else
            {
                startInfo.Arguments = "-WindowStyle Hidden ";
            }
            // https://devblogs.microsoft.com/scripting/how-can-i-expand-the-width-of-the-windows-powershell-console/ entfern: $newsize.width = 120; 
            startInfo.Arguments += "$pshost = get-host; $pswindow = $pshost.ui.rawui; $newsize = $pswindow.buffersize; $newsize.height = 10; $pswindow.windowsize = $newsize; $pswindow.buffersize = $newsize;";
            startInfo.Arguments += "$host.ui.RawUI.WindowTitle = " + QuotePowerShell(strTmpServername) + ";";
            if (strTmpUsername.Length != 0 && strTmpPassword.Length != 0)
            {
                strTmpCredentials = "-Credential $Cred ";
            }
            string WUArguments = "";
            if ((bool)GridMainWindow.Children.OfType<CheckBox>().Where(cb => cb.Name == "CheckboxAccept_" + line.ToString(Global.cultures)).FirstOrDefault().IsChecked)
            {
                WUArguments += "-AcceptAll ";
            }
            if (!(bool)GridMainWindow.Children.OfType<CheckBox>().Where(cb => cb.Name == "CheckboxDrivers_" + line.ToString(Global.cultures)).FirstOrDefault().IsChecked)
            {
                WUArguments += "-NotCategory Drivers ";
            }
            if (!deferReboot && (bool)GridMainWindow.Children.OfType<CheckBox>().Where(cb => cb.Name == "CheckboxReboot_" + line.ToString(Global.cultures)).FirstOrDefault().IsChecked)
            {
                WUArguments += "-AutoReboot ";
            }
            else if (deferReboot)
            {
                WUArguments += "-IgnoreReboot ";
            }
            if ((bool)GridMainWindow.Children.OfType<CheckBox>().Where(cb => cb.Name == "CheckboxMail_" + line.ToString(Global.cultures)).FirstOrDefault().IsChecked)
            {
                string strTmpSMTPServer = Global.TableSettings.Rows[0]["SMTPServer"].ToString();
                string strTmpSMTPPort = Global.TableSettings.Rows[0]["SMTPPort"].ToString();
                string strTmpMailFrom = Global.TableSettings.Rows[0]["MailFrom"].ToString();
                string strTmpMailTo = Global.TableSettings.Rows[0]["MailTo"].ToString();
                if ((strTmpSMTPServer.Length != 0) && (strTmpSMTPPort.Length != 0) && (strTmpMailFrom.Length != 0) && (strTmpMailTo.Length != 0))
                {
                    WUArguments += "-SendReport -PSWUSettings @{ SmtpServer = " + QuotePowerShell(strTmpSMTPServer) +
                        "; Port = " + QuotePowerShell(strTmpSMTPPort) + "; From = " + QuotePowerShell(strTmpMailFrom) +
                        "; To = " + QuotePowerShell(strTmpMailTo) + " } ";
                }
            }

            string strWUArgument = "Install-WindowsUpdate -Verbose " + WUArguments + Global.TableSettings.Rows[0]["PSWUCommands"].ToString();
            startInfo.Arguments += "try { Invoke-Command -ErrorAction Stop " + strTmpCredentials + "-ConfigurationName " + QuotePowerShell(strTmpVirtualAccount) + " -ComputerName " + QuotePowerShell(strTmpServername) + " { $ErrorActionPreference = 'Stop'; " + strWUArgument + " }; exit 0 } catch { Write-Error $_; exit 1 }";

            PreparePowerShellProcess(startInfo, strTmpUsername, strTmpPassword);
            return startInfo;
        }

        public static System.Threading.Tasks.Task<bool> OpenPowerShellUpdate(int line, Grid GridMainWindow, ConnectionTarget target, ProcessStartInfo startInfo)
        {
            var completion = new System.Threading.Tasks.TaskCompletionSource<bool>(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
            string strTmpServername = target.Server;
            GridMainWindow.Children.OfType<Button>().Where(btn => btn.Name.Equals("ButtonTime_" + line.ToString(Global.cultures), StringComparison.Ordinal)).FirstOrDefault().Visibility = System.Windows.Visibility.Visible;
            GridMainWindow.Children.OfType<Button>().Where(btn => btn.Name.Equals("ButtonTime_" + line.ToString(Global.cultures), StringComparison.Ordinal)).FirstOrDefault().Content = DateTime.Now.ToString("HH:mm:ss", Global.cultures);
            GridMainWindow.Children.OfType<Button>().Where(btn => btn.Name.Equals("ButtonStart_" + line.ToString(Global.cultures), StringComparison.Ordinal)).FirstOrDefault().Visibility = System.Windows.Visibility.Hidden;
            try
            {
                UpdateStatusGUI(line, "progress", GridMainWindow);
                var process = Process.Start(startInfo);
                string pid = process.Id.ToString(Global.cultures);
                Global.TableRuntime.Rows[line]["PID"] = pid;
                process.Exited += (sender, args) =>
                {
                    try
                    {
                        int exitCode;
                        using (process) exitCode = process.ExitCode;
                        GridMainWindow.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            bool success = false;
                            try
                            {
                                var row = Global.TableRuntime.Rows[line];
                                if (row["PID"].ToString() != pid) return;
                                if (!target.MatchesIdentity(row))
                                {
                                    row["PID"] = "error";
                                    WriteLogFile(2, "Server identity changed while the update was running for " + strTmpServername);
                                    UpdateStatusGUI(line, "error", GridMainWindow);
                                    return;
                                }
                                if (exitCode == 0)
                                {
                                    row["PID"] = "";
                                    UpdateStatusGUI(line, "finished", GridMainWindow);
                                    GridMainWindow.Children.OfType<Button>().First(btn => btn.Name == "ButtonTime_" + line.ToString(Global.cultures)).Content =
                                        "Fin " + DateTime.Now.ToString("HH:mm:ss", Global.cultures);
                                    WriteLogFile(0, "Update process completed successfully for " + strTmpServername);
                                    success = true;
                                }
                                else
                                {
                                    row["PID"] = "error";
                                    WriteLogFile(2, "Update process for " + strTmpServername + " exited with code " + exitCode);
                                    UpdateStatusGUI(line, "error", GridMainWindow);
                                }
                            }
                            catch (Exception error) when (error is InvalidOperationException || error is ArgumentException ||
                                error is IOException || error is IndexOutOfRangeException || error is NullReferenceException)
                            {
                                WriteLogFile(2, "Could not display the update result for " + strTmpServername + ": " + error.Message);
                            }
                            finally
                            {
                                completion.TrySetResult(success);
                            }
                        }));
                    }
                    catch (Exception error) when (error is InvalidOperationException || error is ArgumentException ||
                        error is System.ComponentModel.Win32Exception)
                    {
                        WriteLogFile(2, "Could not read the update result for " + strTmpServername + ": " + error.Message);
                        try
                        {
                            if (!GridMainWindow.Dispatcher.HasShutdownStarted)
                                GridMainWindow.Dispatcher.BeginInvoke(new Action(() =>
                                {
                                    if (line >= Global.TableRuntime.Rows.Count) return;
                                    var row = Global.TableRuntime.Rows[line];
                                    if (row["PID"].ToString() != pid) return;
                                    row["PID"] = "error";
                                    UpdateStatusGUI(line, "error", GridMainWindow);
                                }));
                        }
                        catch (InvalidOperationException dispatchError)
                        {
                            WriteLogFile(2, "Could not update the status for " + strTmpServername + ": " + dispatchError.Message);
                        }
                        finally { completion.TrySetResult(false); }
                    }
                };
                process.EnableRaisingEvents = true;
                WriteLogFile(0, "Update started on " + strTmpServername);
            }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception || error is InvalidOperationException || error is CryptographicException)
            {
                Global.TableRuntime.Rows[line]["PID"] = "error";
                WriteLogFile(2, "Update could not start: " + error.Message);
                try { UpdateStatusGUI(line, "error", GridMainWindow); }
                finally { completion.TrySetResult(false); }
            }
            return completion.Task;
        }

        internal static DateTime GetBootTime(ConnectionTarget target)
        {
            using (var runspace = RunspaceFactory.CreateRunspace(InitialSessionState.CreateDefault()))
            {
                runspace.Open();
                using (var pipeline = runspace.CreatePipeline())
                {
                    ConfigureRemotePipeline(pipeline, target.Server, target.Username, target.Password,
                        "(Get-CimInstance Win32_OperatingSystem -ErrorAction Stop).LastBootUpTime.ToUniversalTime().Ticks");
                    var results = pipeline.Invoke();
                    if (results.Count != 1 || !long.TryParse(results[0].ToString(), out long ticks))
                        throw new InvalidOperationException();
                    return new DateTime(ticks, DateTimeKind.Utc);
                }
            }
        }
        public static string AskPendingStatus(ConnectionTarget target)
        {
            string strScriptBlock = @"
$ErrorActionPreference = 'Stop'
function Test-RegistryKey {
    param([string]$Key)
    $item = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($Key)
    if ($null -eq $item) { return $false }
    $item.Dispose()
    return $true
}
function Get-RegistryValue {
    param([string]$Key, [string]$Name)
    $item = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($Key)
    if ($null -eq $item) { return $null }
    try { return $item.GetValue($Name, $null) }
    finally { $item.Dispose() }
}
function Test-RegistryValue {
    param([string]$Key, [string]$Name)
    $item = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey($Key)
    if ($null -eq $item) { return $false }
    try { return $item.GetValueNames() -contains $Name }
    finally { $item.Dispose() }
}
$tests = @(
    { Test-RegistryKey 'SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending' }
    { Test-RegistryKey 'SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootInProgress' }
    { Test-RegistryKey 'SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired' }
    { Test-RegistryKey 'SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\PackagesPending' }
    { Test-RegistryKey 'SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\PostRebootReporting' }
    { [bool](Get-RegistryValue 'SYSTEM\CurrentControlSet\Control\Session Manager' 'PendingFileRenameOperations') }
    { [bool](Get-RegistryValue 'SYSTEM\CurrentControlSet\Control\Session Manager' 'PendingFileRenameOperations2') }
    { $value = Get-RegistryValue 'SOFTWARE\Microsoft\Updates' 'UpdateExeVolatile'; $null -ne $value -and $value -ne 0 }
    { Test-RegistryValue 'SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce' 'DVDRebootSignal' }
    { Test-RegistryKey 'SOFTWARE\Microsoft\ServerManager\CurrentRebootAttempts' }
    { Test-RegistryValue 'SYSTEM\CurrentControlSet\Services\Netlogon' 'JoinDomain' }
    { Test-RegistryValue 'SYSTEM\CurrentControlSet\Services\Netlogon' 'AvoidSpnSet' }
    {
        $active = Get-RegistryValue 'SYSTEM\CurrentControlSet\Control\ComputerName\ActiveComputerName' 'ComputerName'
        $configured = Get-RegistryValue 'SYSTEM\CurrentControlSet\Control\ComputerName\ComputerName' 'ComputerName'
        $null -ne $active -and $null -ne $configured -and $active -ne $configured
    }
    {
        $item = [Microsoft.Win32.Registry]::LocalMachine.OpenSubKey('SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Services\Pending')
        if ($null -eq $item) { return $false }
        try { return $item.SubKeyCount -gt 0 }
        finally { $item.Dispose() }
    }
)
foreach ($test in $tests) {
    if (& $test) {
        return 'REBOOT'
    }
}
return 'OK'
            ";

            using (var runspace = RunspaceFactory.CreateRunspace(InitialSessionState.CreateDefault()))
            {
                runspace.Open();
                using (var pipeline = runspace.CreatePipeline())
                {
                    ConfigureRemotePipeline(pipeline, target.Server, target.Username, target.Password, strScriptBlock);
                    var results = pipeline.Invoke();
                    if (results.Count == 1)
                    {
                        if (results[0].ToString() == "REBOOT") return "pending";
                        if (results[0].ToString() == "OK") return "clear";
                    }
                    WriteLogFile(2, "Unexpected pending-reboot response from " + target.Server);
                    return "error";
                }
            }
        }
        public static string GetIPfromHostname(string Servername)
        {
            if (Servername.Length == 0) { return ""; }
            try
            {
                IPHostEntry hostEntry = Dns.GetHostEntry(Servername);
                if (IsLocalHost(hostEntry))
                {
                    WriteLogFile(0, "Returned IP 127.0.0.1 for " + Servername.ToUpper(Global.cultures) + " (localhost)", true);
                    return "127.0.0.1";
                }
                var address = hostEntry.AddressList.FirstOrDefault();
                if (address == null) return "";
                WriteLogFile(0, "Returned IP " + address + " for " + Servername.ToUpper(Global.cultures), true);
                return address.ToString();
            }
            catch (Exception ee) when (ee is System.Net.Sockets.SocketException || ee is ArgumentException)
            {
                WriteLogFile(1, "Could not get IP for Servername: " + Servername + ": " + ee.Message);
                return "";
            }
        }
        public static bool IsLocalHost(IPHostEntry ipAddress)
        {
            return Global.localHost.Value.AddressList.Any(x => ipAddress.AddressList.Any(y => x.Equals(y)));
        }
        public static bool ReadXMLToTable(string xmlFilename, System.Data.DataTable loadTable)
        {
            if (File.Exists(xmlFilename))
            {
                try
                {
                    var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
                    using (var candidate = loadTable.Copy())
                    {
                        using (var reader = XmlReader.Create(xmlFilename, settings)) candidate.ReadXmlSchema(reader);
                        using (var reader = XmlReader.Create(xmlFilename, settings)) candidate.ReadXml(reader);
                        loadTable.Merge(candidate, false, System.Data.MissingSchemaAction.Add);
                    }
                    WriteLogFile(0, xmlFilename + " successfully loaded");
                    return true;
                }
                catch (Exception ee) when (ee is XmlException || ee is IOException || ee is UnauthorizedAccessException ||
                    ee is System.Data.DataException || ee is ArgumentException || ee is InvalidOperationException)
                {
                    WriteLogFile(2, xmlFilename + " not imported:" + ee.Message.ToString(Global.cultures));
                    return false;
                }
            }
            WriteLogFile(1, xmlFilename + " not found");
            return false;
        }
        public static bool WriteTableToXML(System.Data.DataTable saveTable, string xmlFilename)
        {
            string destination = Path.GetFullPath(xmlFilename);
            string temporary = destination + "." + Guid.NewGuid().ToString("N", System.Globalization.CultureInfo.InvariantCulture) + ".tmp";
            try
            {
                saveTable.WriteXml(temporary, System.Data.XmlWriteMode.WriteSchema);
                if (File.Exists(destination)) File.Replace(temporary, destination, null);
                else File.Move(temporary, destination);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                WriteLogFile(2, "Could not save " + xmlFilename + ": " + error.Message);
                return false;
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            WriteLogFile(0, xmlFilename + " successfully saved");
            return true;
        }
        public static bool CreateLogFile()
        {
            try
            {
                // Check Directory if there are write rights
                System.Security.AccessControl.DirectorySecurity ds = Directory.GetAccessControl(System.AppDomain.CurrentDomain.BaseDirectory);
                // Create Logfile
                using (Global.streamLogFile = File.AppendText(Global.strLogFile))
                {
                    Global.streamLogFile.WriteLine(System.DateTime.Now.ToString("yyyy.MM.dd_HHmmss", Global.cultures) + Global.stringTab + "INFO" + Global.stringTab + "Logfile created");
                }
                // Set Global variable that 
                Global.bDirectoryWritable = true;
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                Global.bDirectoryWritable = false;
                return false;
            }
        }
        public static void WriteLogFile(int iClassification, string strArgument)
        {
            WriteLogFile(iClassification, strArgument, false);
        }
        public static void WriteLogFile(int iClassification, string strArgument, bool bVerbose)
        {
            // Return if Global Verbose is false and the LogMessage is indicated as Verbose Log
            if (!Global.bVerboseLog && bVerbose) { return; }
            if (Global.bDirectoryWritable)
            {
                // Create Classification string
                string strClassification;
                if (iClassification == 0)
                {
                    strClassification = "INFO";
                }
                else if (iClassification == 1)
                {
                    strClassification = "WARNING";
                }
                else if (iClassification == 2)
                {
                    strClassification = "ERROR";
                }
                else
                {
                    strClassification = "UNKNOWN";
                }
                // Write Log Entry
                try
                {
                    lock (LogSync)
                    using (var logWriter = File.AppendText(Global.strLogFile))
                    {
                        logWriter.WriteLine(DateTime.Now.ToString("yyyy.MM.dd_HHmmss", Global.cultures) + Global.stringTab + strClassification + Global.stringTab + strArgument);
                    }
                }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
                {
                    Trace.TraceWarning("RemoteUpdate log unavailable: {0}", error.Message);
                }
            }
        }
        public static string CheckServiceStatus(string strServiceName)
        {
            using (ServiceController sc = new ServiceController(strServiceName))
            {
                switch (sc.Status)
                {
                    case ServiceControllerStatus.Running:
                        return "Running";
                    case ServiceControllerStatus.Stopped:
                        return "Stopped";
                    case ServiceControllerStatus.Paused:
                        return "Paused";
                    case ServiceControllerStatus.StopPending:
                        return "Stopping";
                    case ServiceControllerStatus.StartPending:
                        return "Starting";
                    default:
                        return "Status Changing";
                }
            }
        }
        public static bool CheckWinRMStatus(out string strMessage)
        {
            strMessage = "";
            string strTrustedHostsLine;
            try
            {
                if (CheckServiceStatus("WinRM") != "Running")
                {
                    strMessage = "WinRM service is not running.";
                    return false;
                }
                var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cscript.exe"),
                    "//NoLogo \"" + Path.Combine(Environment.SystemDirectory, "winrm.vbs") + "\" get winrm/config/client")
                {
                    UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true
                };
                using (var process = Process.Start(start))
                {
                    var output = process.StandardOutput.ReadToEndAsync();
                    if (!process.WaitForExit(5000))
                    {
                        if (!process.HasExited) process.Kill();
                        strMessage = "WinRM status check timed out after 5 seconds.";
                        return false;
                    }
                    string entry = output.GetAwaiter().GetResult().Split('\n')
                        .FirstOrDefault(text => text.TrimStart().StartsWith("TrustedHosts", StringComparison.OrdinalIgnoreCase));
                    if (process.ExitCode != 0 || entry == null) throw new InvalidOperationException();
                    strTrustedHostsLine = entry.Split('=').Last().Trim();
                }
                //if (strTrustedHostsLine.Length == 0)
                if (strTrustedHostsLine.Length == 0 || strTrustedHostsLine == "TrustedHosts")
                {
                    strMessage = "No hosts are in the TrustedHosts list.";
                    Tasks.WriteLogFile(0, strMessage, true);
                    return false;
                }
                if (!strTrustedHostsLine.Contains("*"))
                {
                    strMessage = "The following hosts are in the TrustedHosts list: " + strTrustedHostsLine.Replace(",", ", ").ToUpper(Global.cultures);
                    Tasks.WriteLogFile(0, strMessage, true);
                    return false;
                }
            }
            catch (Exception ee) when (ee is System.ComponentModel.Win32Exception || ee is InvalidOperationException || ee is IOException)
            {
                strMessage = "An error occured while retrieving the WinRM TrustedHosts list. ";
                WriteLogFile(2, strMessage + ee.Message, true);
                return false;
            }
            strMessage = "WinRM service is running and * is in the TrustedHosts list.";
            Tasks.WriteLogFile(0, strMessage, true);
            return true;
        }
        public static void SetServiceStartup(string strServicename, string strStartType)
        {
            using (Process p = new Process())
            {
                p.StartInfo.FileName = "cmd.exe";
                p.StartInfo.Arguments = "/c sc config \"" + strServicename + "\" start=" + strStartType;
                p.StartInfo.UseShellExecute = true;
                p.Start();
                p.WaitForExit(5000);
            }
        }
        public static bool GetServiceStartup(string strServicename)
        {
            // https://social.msdn.microsoft.com/Forums/vstudio/en-US/f2fed453-edca-44bb-8f70-197d9bcddc41/get-startup-type-of-a-windows-service?forum=netfxbcl

            RegistryKey reg = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\services\" + strServicename);
            int startupTypeValue = (int)reg.GetValue("Start");
            switch (startupTypeValue)
            {
                case 0:
                    // startupType = "BOOT";
                    return false;
                case 1:
                    // startupType = "SYSTEM";
                    return false;
                case 2:
                    //startupType = "AUTOMATIC";
                    return true;
                case 3:
                    //startupType = "MANUAL";
                    return true;
                case 4:
                    //startupType = "DISABLED";
                    return false;
                default:
                    //startupType = "UNKNOWN";
                    return false;
            }
        }
        public static void StartService(string strServicename)
        {

            if (!GetServiceStartup(strServicename))
            {
                SetServiceStartup(strServicename, "demand");
            }
            using (ServiceController service = new ServiceController(strServicename))
            {
                if (service.Status != ServiceControllerStatus.Running)
                {
                    service.Start();
                    service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromMilliseconds(5000));
                }
            }
        }
        public static void SetTrustedHosts(string strTrustedHosts)
        {
            var sessionState = InitialSessionState.CreateDefault();
            using (var psRunspace = RunspaceFactory.CreateRunspace(sessionState))
            {
                psRunspace.Open();
                Pipeline pipeline = psRunspace.CreatePipeline();
                var command = new Command("Set-Item");
                command.Parameters.Add("Path", @"WSMan:\localhost\Client\TrustedHosts");
                command.Parameters.Add("Value", strTrustedHosts);
                command.Parameters.Add("Force");
                command.Parameters.Add("ErrorAction", ActionPreference.Stop);
                pipeline.Commands.Add(command);
                pipeline.Invoke();
            }
        }
        public static bool IsAdministrator()
        {
            return (new WindowsPrincipal(WindowsIdentity.GetCurrent()))
                      .IsInRole(WindowsBuiltInRole.Administrator);
        }
        public static void Elevate(string strArguments)
        {
            try
            {
                using (Process p = new Process())
                {
                    p.StartInfo.Verb = "runas";
                    p.StartInfo.WorkingDirectory = Environment.CurrentDirectory;
                    p.StartInfo.FileName = Process.GetCurrentProcess().MainModule.FileName;
                    p.StartInfo.Arguments = strArguments;
                    p.StartInfo.UseShellExecute = true;
                    p.Start();
                    p.WaitForExit(5000);
                }
                WriteLogFile(0, "UAC Elevation successfull");
            }
            catch (Exception ee) when (ee is System.ComponentModel.Win32Exception || ee is InvalidOperationException)
            {
                WriteLogFile(2, "UAC Elevation error: " + ee.Message);
            }
        }
        public static bool SendTestMail(string strSMTPServer, string strSMTPPort, string strMailFrom, string strMailTo)
        {
            int port;
            if (!int.TryParse(strSMTPPort, out port) || port < 1 || port > 65535)
            {
                WriteLogFile(2, "Invalid SMTP port.");
                return false;
            }
            try
            {
                using (MailMessage mail = new MailMessage())
                {
                    mail.From = new MailAddress(strMailFrom);
                    mail.To.Add(strMailTo);
                    mail.Subject = "Test Mail from RemoteUpdate";
                    mail.Body = "This is a Test Mail from RemoteUpdate to check if the SMTP Settings are OK.";
                    using (SmtpClient SmtpServer = new SmtpClient(strSMTPServer))
                    {
                        SmtpServer.Port = port;
                        SmtpServer.Timeout = 1000;
                        SmtpServer.Send(mail);
                        Tasks.WriteLogFile(0, "Test Mail was sent to " + strMailTo);
                    }
                }
            }
            catch (SmtpException ee)
            {
                Tasks.WriteLogFile(2, "Test Mail had an error while sending: " + ee.Message);
                return false;
            }
            catch (FormatException error)
            {
                WriteLogFile(2, "Invalid mail address: " + error.Message);
                return false;
            }
            return true;
        }
        public static void LockAndWriteDataTable(System.Data.DataTable tmpTable, int line, string strColumn, string strValue, int iTimeout)
        {
            var dispatcher = System.Windows.Application.Current.Dispatcher;
            if (!dispatcher.CheckAccess())
            {
                if (!dispatcher.HasShutdownStarted)
                    dispatcher.BeginInvoke(new Action(() => LockAndWriteDataTable(tmpTable, line, strColumn, strValue, iTimeout)));
                return;
            }
            if (Monitor.TryEnter(tmpTable.Rows.SyncRoot, iTimeout))
            {
                try
                {
                    tmpTable.Rows[line][strColumn] = strValue;
                }
                finally
                {
                    Monitor.Exit(tmpTable.Rows.SyncRoot);
                }
            }
            else
            {
                WriteLogFile(1, "Locking of Table " + tmpTable.TableName.ToString(Global.cultures) + " in Row " + line + " and Column " + strColumn + " failed.", true);
            }
        }
        public static string GetFinalRedirect(string url)
        {
            if (string.IsNullOrWhiteSpace(url))
                return url;

            int maxRedirCount = 8;  // prevent infinite loops
            string newUrl = url;
            do
            {
                HttpWebRequest req = null;
                HttpWebResponse resp = null;
                try
                {
                    Uri uurl = new Uri(url);
                    req = (HttpWebRequest)WebRequest.Create(new Uri(url));
                    req.Method = "HEAD";
                    req.Timeout = 15000;
                    req.ReadWriteTimeout = 15000;
                    req.AllowAutoRedirect = false;
                    resp = (HttpWebResponse)req.GetResponse();
                    switch (resp.StatusCode)
                    {
                        case HttpStatusCode.OK:
                            return newUrl;
                        case HttpStatusCode.Redirect:
                        case HttpStatusCode.MovedPermanently:
                        case HttpStatusCode.RedirectKeepVerb:
                        case HttpStatusCode.RedirectMethod:
                            newUrl = resp.Headers["Location"];
                            if (newUrl == null)
                                return url;

                            if (newUrl.IndexOf("://", System.StringComparison.Ordinal) == -1)
                            {
                                // Doesn't have a URL Schema, meaning it's a relative or absolute URL
                                Uri u = new Uri(new Uri(url), newUrl);
                                newUrl = u.ToString();
                            }
                            break;
                        default:
                            return newUrl;
                    }
                    url = newUrl;
                }
                catch (WebException)
                {
                    // Return the last known good URL
                    return newUrl;
                }
                catch (UriFormatException)
                {
                    return null;
                }
                finally
                {
                    if (resp != null)
                        resp.Close();
                }
            } while (maxRedirCount-- > 0);

            return newUrl;
        }
        public static void CheckLatestVersion()
        {
            try
            {
                // Check Directory if there are write rights
                string strCurrentDirectory = System.AppDomain.CurrentDomain.BaseDirectory;
                System.Security.AccessControl.DirectorySecurity ds = Directory.GetAccessControl(strCurrentDirectory);
                string strLatestVersionUrl = Tasks.GetFinalRedirect("https://github.com/aimaat/RemoteUpdate/releases/latest");
                Uri releaseUri;
                Version LatestVersion;
                if (!Uri.TryCreate(strLatestVersionUrl, UriKind.Absolute, out releaseUri))
                    throw new FormatException(Properties.Resources.ResourceManager.GetString("InvalidReleaseUrl", Global.cultures));
                string strLatestVersion = Uri.UnescapeDataString(releaseUri.AbsolutePath.TrimEnd('/').Split('/').Last()).TrimStart('v', 'V');
                if (!Version.TryParse(strLatestVersion, out LatestVersion))
                    throw new FormatException("Invalid release version: " + strLatestVersion);
                Version ActualVersion = System.Reflection.Assembly.GetEntryAssembly().GetName().Version;
                //Version LatestVersion = new Version("0.3.2.3");
                if (LatestVersion > ActualVersion)
                {
                    Tasks.WriteLogFile(0, "New version is available; Installed: " + ActualVersion.ToString() + "; New Version: " + strLatestVersion);
                    Global.bNewVersionOnline = true;
                }
                else
                {
                    Tasks.WriteLogFile(0, "No new version was found");
                    Global.bNewVersionOnline = false;
                }
            }
            catch (Exception ee) when (ee is WebException || ee is FormatException || ee is IOException || ee is UnauthorizedAccessException || ee is System.Security.SecurityException)
            {
                Tasks.WriteLogFile(2, "An error occured while searching for a new version: " + ee.Message);
                Global.bNewVersionOnline = false;
            }
        }
        internal static void ValidateUpdate(string candidate)
        {
            var installed = typeof(Tasks).Assembly.GetName();
            var update = System.Reflection.AssemblyName.GetAssemblyName(candidate);
            if (!string.Equals(update.Name, installed.Name, StringComparison.Ordinal) ||
                update.Version <= installed.Version ||
                !(update.GetPublicKeyToken() ?? Array.Empty<byte>()).SequenceEqual(installed.GetPublicKeyToken() ?? Array.Empty<byte>()))
                throw new InvalidDataException(Properties.Resources.ResourceManager.GetString("InvalidUpdate", Global.cultures));
        }

        internal static void StartUpdateInstaller(string candidate)
        {
            using (var current = Process.GetCurrentProcess())
            {
                string destination = current.MainModule.FileName;
                var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = Path.GetDirectoryName(destination)
                };
                // The helper waits for the application to release its executable.
                // File.Replace creates the backup in the same operation as the replacement.
                const string install = @"
$ErrorActionPreference = 'Stop'
$source = $env:REMOTEUPDATE_STAGE
$target = $env:REMOTEUPDATE_TARGET
$backup = $target + '.bak'
$installed = $false
try {
    $parent = Get-Process -Id $env:REMOTEUPDATE_PARENT -ErrorAction SilentlyContinue
    if ($parent -and !$parent.WaitForExit(30000)) { throw 'Application did not close in time.' }
    [IO.File]::Replace($source, $target, $backup)
    $installed = $true
    $app = [Diagnostics.Process]::Start($target)
    if ($app.WaitForExit(3000) -and $app.ExitCode -ne 0) { throw 'Updated application exited with an error.' }
} catch {
    $reason = $_.Exception.Message
    if ($installed) {
        [IO.File]::Replace($backup, $target, $source)
        [Diagnostics.Process]::Start($target) | Out-Null
    }
    Add-Type -AssemblyName PresentationFramework
    [System.Windows.MessageBox]::Show($reason, 'RemoteUpdate') | Out-Null
} finally {
    if ([IO.File]::Exists($source)) { [IO.File]::Delete($source) }
}";
                start.EnvironmentVariables["REMOTEUPDATE_STAGE"] = candidate;
                start.EnvironmentVariables["REMOTEUPDATE_TARGET"] = destination;
                start.EnvironmentVariables["REMOTEUPDATE_PARENT"] = current.Id.ToString(Global.cultures);
                start.Arguments = "-NoProfile -NonInteractive -EncodedCommand " +
                    Convert.ToBase64String(Encoding.Unicode.GetBytes(install));
                using (Process.Start(start)) { }
            }
        }
        public static void UpdateStatusGUI(int line, string strStatus, Grid GridMainWindow)
        {
            if (strStatus == "progress")
            {
                Uri UriImage;
                if ((line + 1) % 2 == 0)
                {
                    UriImage = new Uri(@"pack://application:,,,/Pictures/loading_lightgray.gif", UriKind.Absolute);
                }
                else
                {
                    UriImage = new Uri(@"pack://application:,,,/Pictures/loading_gray.gif", UriKind.Absolute);
                }
                GifImage tmpGifImage = GridMainWindow.Children.OfType<GifImage>().Where(gif => gif.Name.Equals("gifImage_" + line.ToString(Global.cultures), StringComparison.Ordinal)).FirstOrDefault();
                tmpGifImage.Source = new System.Windows.Media.Imaging.BitmapImage(UriImage);
                tmpGifImage.Visibility = System.Windows.Visibility.Visible;
                tmpGifImage.StartAnimation();
            }
            else if (strStatus == "error")
            {
                Uri UriImage = new Uri(@"pack://application:,,,/Pictures/error.gif", UriKind.Absolute);
                GifImage tmpGifImage = GridMainWindow.Children.OfType<GifImage>().Where(gif => gif.Name.Equals("gifImage_" + line.ToString(Global.cultures), StringComparison.Ordinal)).FirstOrDefault();
                tmpGifImage.StopAnimation();
                tmpGifImage.Source = new System.Windows.Media.Imaging.BitmapImage(UriImage);
                tmpGifImage.Visibility = System.Windows.Visibility.Visible;
            }
            else if (strStatus == "finished")
            {
                Uri UriImage = new Uri(@"pack://application:,,,/Pictures/checkmark.gif", UriKind.Absolute);
                GifImage tmpGifImage = GridMainWindow.Children.OfType<GifImage>().Where(gif => gif.Name.Equals("gifImage_" + line.ToString(Global.cultures), StringComparison.Ordinal)).FirstOrDefault();
                tmpGifImage.StopAnimation();
                tmpGifImage.Source = new System.Windows.Media.Imaging.BitmapImage(UriImage);
                tmpGifImage.Visibility = System.Windows.Visibility.Visible;
                //tmpGifImage.UpdateLayout();
            }
            else if (strStatus == "pending")
            {
                Uri UriImage = new Uri(@"pack://application:,,,/Pictures/restart.gif", UriKind.Absolute);
                GifImage tmpGifImage = GridMainWindow.Children.OfType<GifImage>().Where(gif => gif.Name.Equals("gifImage_" + line.ToString(Global.cultures), StringComparison.Ordinal)).FirstOrDefault();
                tmpGifImage.StopAnimation();
                tmpGifImage.Source = new System.Windows.Media.Imaging.BitmapImage(UriImage);
                tmpGifImage.Visibility = System.Windows.Visibility.Visible;
            }
            else if (strStatus == "clear")
            {
                GifImage tmpGifImage = GridMainWindow.Children.OfType<GifImage>().Where(gif => gif.Name.Equals("gifImage_" + line.ToString(Global.cultures), StringComparison.Ordinal)).FirstOrDefault();
                tmpGifImage.StopAnimation();
                tmpGifImage.Visibility = System.Windows.Visibility.Hidden;
            }
            else
            {

            }
        }
        public static void StartReboot(ConnectionTarget target)
        {
            using (var runspace = RunspaceFactory.CreateRunspace(InitialSessionState.CreateDefault()))
            {
                runspace.Open();
                using (var pipeline = runspace.CreatePipeline())
                {
                    ConfigureRemotePipeline(pipeline, target.Server, target.Username, target.Password, "Restart-Computer -Force");
                    pipeline.Invoke();
                    WriteLogFile(0, "Restart requested for " + target.Server);
                }
            }
        }
        internal static void ScheduleOrderedReboot(ConnectionTarget target)
        {
            using (var runspace = RunspaceFactory.CreateRunspace(InitialSessionState.CreateDefault()))
            {
                runspace.Open();
                using (var pipeline = runspace.CreatePipeline())
                {
                    ConfigureRemotePipeline(pipeline, target.Server, target.Username, target.Password,
                        "& (Join-Path $env:SystemRoot 'System32\\shutdown.exe') /r /t 5 /f; if ($LASTEXITCODE -ne 0) { throw 'Failed to schedule restart.' }");
                    pipeline.Invoke();
                    WriteLogFile(0, "Ordered restart scheduled for " + target.Server);
                }
            }
        }
    }
}
