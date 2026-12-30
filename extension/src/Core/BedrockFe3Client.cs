using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace MoonLauncher.Core.Game.Bedrock
{
    public class BedrockFe3Client
    {
        private const string ServiceUrl = "https://fe3.delivery.mp.microsoft.com/ClientWebService/client.asmx/secured";
        private const string ExpectedHost = "tlu.dl.delivery.mp.microsoft.com";
        private const string SoapTemplate = "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:a=\"http://www.w3.org/2005/08/addressing\" xmlns:u=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd\"><s:Header><a:Action s:mustUnderstand=\"1\">http://www.microsoft.com/SoftwareDistribution/Server/ClientWebService/GetExtendedUpdateInfo2</a:Action><a:MessageID>urn:uuid:{MSG}</a:MessageID><a:To>https://fe3.delivery.mp.microsoft.com/ClientWebService/client.asmx/secured</a:To><o:Security s:mustUnderstand=\"1\" xmlns:o=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\"><u:Timestamp><u:Created>{CREATED}</u:Created><u:Expires>{EXPIRES}</u:Expires></u:Timestamp><t:WindowsUpdateTicketsToken xmlns:t=\"http://schemas.microsoft.com/msus/2014/10/WindowsUpdateAuthorization\" u:id=\"ClientMSA\"><t:TicketType Name=\"AAD\" Version=\"1.0\" Policy=\"MBI_SSL\"/></t:WindowsUpdateTicketsToken></o:Security></s:Header><s:Body><GetExtendedUpdateInfo2 xmlns=\"http://www.microsoft.com/SoftwareDistribution/Server/ClientWebService\"><protocolVersion>1.81</protocolVersion><updateIDs><UpdateIdentity><UpdateID>{UPDATEID}</UpdateID><RevisionNumber>{REV}</RevisionNumber></UpdateIdentity></updateIDs><infoTypes><XmlUpdateFragmentType>FileUrl</XmlUpdateFragmentType></infoTypes></GetExtendedUpdateInfo2></s:Body></s:Envelope>";

        private readonly HttpClient _httpClient;

        public BedrockFe3Client(HttpMessageHandler handler = null)
        {
            _httpClient = handler == null
                ? new HttpClient(new HttpClientHandler())
                : new HttpClient(handler, false);
        }

        public async Task<BedrockPackageDownloadInfo> ResolveAsync(string updateId, int revision, CancellationToken cancellationToken)
        {
            Guid parsed;
            if (!Guid.TryParse(updateId, out parsed))
            {
                throw new BedrockException(BedrockErrorCode.InvalidUpdateId);
            }

            int rev = revision <= 0 ? 1 : revision;
            DateTime created = DateTime.UtcNow;
            string xml = SoapTemplate
                .Replace("{MSG}", Guid.NewGuid().ToString())
                .Replace("{CREATED}", created.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture))
                .Replace("{EXPIRES}", created.AddMinutes(5).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture))
                .Replace("{UPDATEID}", parsed.ToString())
                .Replace("{REV}", rev.ToString(CultureInfo.InvariantCulture));

            string body;
            int statusCode;
            try
            {
                using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, ServiceUrl))
                {
                    request.Headers.TryAddWithoutValidation("User-Agent", "Windows-Update-Agent/10.0.19041.2546");
                    request.Content = new StringContent(xml, Encoding.UTF8, "application/soap+xml");
                    using (HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false))
                    {
                        body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        statusCode = (int)response.StatusCode;
                        if (statusCode < 200 || statusCode >= 300)
                        {
                            throw new BedrockException(BedrockErrorCode.Fe3Failed, ExtractFaultDetail(body, statusCode));
                        }
                    }
                }
            }
            catch (BedrockException)
            {
                throw;
            }
            catch (HttpRequestException ex)
            {
                throw new BedrockException(BedrockErrorCode.Fe3Failed, Truncate(ex.Message, 160), ex);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                throw new BedrockException(BedrockErrorCode.Fe3Failed, Truncate(ex.Message, 160), ex);
            }

            cancellationToken.ThrowIfCancellationRequested();
            return ParseResponse(body);
        }

        private static BedrockPackageDownloadInfo ParseResponse(string body)
        {
            try
            {
                XDocument doc = XDocument.Parse(body);
                List<KeyValuePair<string, byte[]>> candidates = new List<KeyValuePair<string, byte[]>>();
                foreach (XElement location in doc.Descendants().Where(e => e.Name.LocalName == "FileLocation"))
                {
                    string url = ChildValue(location, "Url");
                    string digestText = ChildValue(location, "FileDigest");
                    if (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(digestText))
                    {
                        continue;
                    }

                    byte[] digest;
                    try
                    {
                        digest = Convert.FromBase64String(digestText);
                    }
                    catch (FormatException)
                    {
                        continue;
                    }

                    if (digest.Length != 20 && digest.Length != 32)
                    {
                        continue;
                    }

                    if (IsTrustedTluUrl(url))
                    {
                        candidates.Add(new KeyValuePair<string, byte[]>(url, digest));
                    }
                }

                if (candidates.Count == 0)
                {
                    throw new BedrockException(BedrockErrorCode.NoPackageUrl);
                }

                int chosenIndex = candidates.FindIndex(c => c.Key.IndexOf("P1=", StringComparison.Ordinal) >= 0);
                KeyValuePair<string, byte[]> chosen = candidates[chosenIndex >= 0 ? chosenIndex : 0];
                return new BedrockPackageDownloadInfo(chosen.Key, chosen.Value);
            }
            catch (BedrockException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new BedrockException(BedrockErrorCode.Fe3Failed, Truncate(ex.Message, 160), ex);
            }
        }

        private static bool IsTrustedTluUrl(string url)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri))
            {
                return false;
            }

            if (!string.IsNullOrEmpty(uri.UserInfo) || !uri.IsDefaultPort)
            {
                return false;
            }

            if (!string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return string.Equals(uri.Host, ExpectedHost, StringComparison.OrdinalIgnoreCase);
        }

        private static string ChildValue(XElement parent, string localName)
        {
            XElement child = parent.Descendants().FirstOrDefault(e => e.Name.LocalName == localName);
            return child == null ? null : child.Value;
        }

        private static string ExtractFaultDetail(string body, int statusCode)
        {
            try
            {
                XDocument doc = XDocument.Parse(body);
                XElement text = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Text" && !string.IsNullOrWhiteSpace(e.Value));
                if (text == null)
                {
                    text = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Subcode" && !string.IsNullOrWhiteSpace(e.Value));
                }

                if (text != null)
                {
                    return Truncate(text.Value.Trim(), 160);
                }
            }
            catch
            {
            }

            return "HTTP " + statusCode.ToString(CultureInfo.InvariantCulture);
        }

        private static string Truncate(string value, int maxLength)
        {
            if (string.IsNullOrEmpty(value))
            {
                return "unknown";
            }

            return value.Length <= maxLength ? value : value.Substring(0, maxLength);
        }
    }
}
