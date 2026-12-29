using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;

namespace Cylearun.Core.Net.CnCNet;

// One negotiation per connection. The server may interleave PING, nickname retries and notices.
internal sealed class IrcSaslLogin
{
    private enum Step { List, Acknowledge, Challenge, Result, Welcome }

    private readonly Func<NetworkCredential> credentials;
    private readonly Func<string, Task> send;
    private readonly string nickname;
    private readonly string userLine;
    private Step expected;
    private bool plainSupported;

    public string? Account { get; private set; }

    public IrcSaslLogin(Func<NetworkCredential> credentials, Func<string, Task> send, string nickname, string userLine)
    {
        this.credentials = credentials;
        this.send = send;
        this.nickname = nickname;
        this.userLine = userLine;
    }

    public async Task ReceiveAsync(string[] args, string text)
    {
        switch (args[0])
        {
            // CAP 302 enables asynchronous capability notifications during registration.
            case "CAP" when args.Length >= 3 && args[2] is "NEW" or "DEL" &&
                            !text.Split(' ').Any(cap => cap is "sasl" || cap.StartsWith("sasl=", StringComparison.Ordinal)):
                break;
            case "CAP" when expected == Step.List && args.Length >= 3 && args[2] == "LS":
                plainSupported |= text.Split(' ').Any(cap => cap == "sasl" ||
                    cap.StartsWith("sasl=", StringComparison.Ordinal) && cap[5..].Split(',').Contains("PLAIN"));
                if (args.Length >= 4 && args[3] == "*") return; // CAP LS 302 continuation
                if (!plainSupported) throw new AuthenticationException("IRC server does not support SASL PLAIN.");
                expected = Step.Acknowledge;
                await send("CAP REQ :sasl").ConfigureAwait(false);
                break;
            case "CAP" when expected == Step.Acknowledge && args.Length >= 3 && args[2] == "ACK" &&
                            text.Split(' ').Contains("sasl"):
                expected = Step.Challenge;
                await send("NICK " + nickname).ConfigureAwait(false);
                await send(userLine).ConfigureAwait(false);
                await send("AUTHENTICATE PLAIN").ConfigureAwait(false);
                break;
            case "AUTHENTICATE" when expected == Step.Challenge && text == "+" &&
                                     (args.Length == 1 || args.Length == 2 && args[1] == "+"):
                expected = Step.Result;
                string response = PlainResponse();
                const int chunk = 400;
                for (int i = 0; i < response.Length; i += chunk)
                    await send("AUTHENTICATE " + response.Substring(i, Math.Min(chunk, response.Length - i))).ConfigureAwait(false);
                // IRCv3 SASL needs a final empty chunk when the last chunk was full.
                if (response.Length % chunk == 0) await send("AUTHENTICATE +").ConfigureAwait(false);
                break;
            case "900" when expected is Step.Result or Step.Welcome && args.Length >= 4:
                Account = args[3];
                break;
            case "903" when expected == Step.Result:
                expected = Step.Welcome;
                await send("CAP END").ConfigureAwait(false);
                break;
            case "001" when expected == Step.Welcome:
                break;
            case "CAP" or "AUTHENTICATE" or "001" or "421" or "ERROR":
            case "901" or "902" or "903" or "904" or "905" or "906" or "907":
                throw new AuthenticationException("IRC SASL authentication failed.");
        }
    }

    private string PlainResponse()
    {
        string account, password;
        try
        {
            var credential = credentials();
            account = credential.UserName;
            password = credential.Password;
        }
        catch (Exception)
        {
            // A credential provider may put private data in its exception (including its inner exceptions).
            throw new AuthenticationException("Unable to read IRC credentials.");
        }

        if (string.IsNullOrWhiteSpace(account) || account.Contains('\0') ||
            string.IsNullOrEmpty(password) || password.Contains('\0'))
            throw new AuthenticationException("Invalid IRC credentials.");

        Account = account;
        var bytes = Encoding.UTF8.GetBytes("\0" + account + "\0" + password);
        try { return Convert.ToBase64String(bytes); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
}
