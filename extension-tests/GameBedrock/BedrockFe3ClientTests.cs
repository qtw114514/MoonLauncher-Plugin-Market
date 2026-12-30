using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MoonLauncher.Core.Game.Bedrock;
using Xunit;

namespace MoonLauncher.Tests.Game.Bedrock
{
    public class BedrockFe3ClientTests
    {
        private const string UpdateId = "3738c248-0603-4560-abf4-fdd66e7cd852";

        [Fact]
        public async Task ResolveSendsSoapXmlAndSelectsTluP1Url()
        {
            string digest20 = Convert.ToBase64String(Enumerable.Repeat((byte)1, 20).ToArray());
            string digest32 = Convert.ToBase64String(Enumerable.Repeat((byte)2, 32).ToArray());
            string soap = "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body><FileLocations>" +
                Location("https://dl.delivery.mp.microsoft.com/helper", digest32) +
                Location("https://tlu.dl.delivery.mp.microsoft.com/plain", digest32) +
                Location("https://tlu.dl.delivery.mp.microsoft.com/main?P1=token", digest20) +
                "</FileLocations></s:Body></s:Envelope>";
            StubHandler handler = new StubHandler(HttpStatusCode.OK, soap);
            BedrockFe3Client client = new BedrockFe3Client(handler);

            BedrockPackageDownloadInfo info = await client.ResolveAsync(UpdateId, 0, CancellationToken.None);

            Assert.Equal("https://tlu.dl.delivery.mp.microsoft.com/main?P1=token", info.Url);
            Assert.Equal(20, info.Digest.Length);
            Assert.NotNull(handler.LastContentType);
            Assert.Contains("application/soap+xml", handler.LastContentType);
            Assert.Contains("charset=utf-8", handler.LastContentType);
            Assert.False(handler.HadSoapAction);
            Assert.Contains(UpdateId, handler.LastBody);
            Assert.Contains("TicketType", handler.LastBody);
            Assert.Contains("<RevisionNumber>1</RevisionNumber>", handler.LastBody);
        }

        [Fact]
        public async Task ResolveSkipsInvalidDigestLengthsAndNonTluHosts()
        {
            string badDigest = Convert.ToBase64String(new byte[24]);
            string goodDigest = Convert.ToBase64String(Enumerable.Repeat((byte)3, 32).ToArray());
            string soap = "<Envelope><Body>" +
                Location("https://tlu.dl.delivery.mp.microsoft.com/bad?P1=x", badDigest) +
                Location("https://user@tlu.dl.delivery.mp.microsoft.com/creds?P1=x", goodDigest) +
                Location("https://tlu.dl.delivery.mp.microsoft.com:8443/port?P1=x", goodDigest) +
                Location("https://tlu.dl.delivery.mp.microsoft.com.evil.test/fake?P1=x", goodDigest) +
                Location("https://tlu.dl.delivery.mp.microsoft.com/good", goodDigest) +
                "</Body></Envelope>";
            BedrockFe3Client client = new BedrockFe3Client(new StubHandler(HttpStatusCode.OK, soap));

            BedrockPackageDownloadInfo info = await client.ResolveAsync(UpdateId, 1, CancellationToken.None);

            Assert.Equal("https://tlu.dl.delivery.mp.microsoft.com/good", info.Url);
            Assert.Equal(32, info.Digest.Length);
        }

        [Fact]
        public async Task ResolveThrowsNoPackageUrlForEmptyOrOnlyNonTlu()
        {
            string digest = Convert.ToBase64String(new byte[20]);
            BedrockFe3Client emptyClient = new BedrockFe3Client(new StubHandler(HttpStatusCode.OK, "<Envelope><Body /></Envelope>"));
            BedrockException emptyError = await Assert.ThrowsAsync<BedrockException>(
                () => emptyClient.ResolveAsync(UpdateId, 1, CancellationToken.None));
            Assert.Equal(BedrockErrorCode.NoPackageUrl, emptyError.Code);

            string nonTlu = "<Envelope><Body>" + Location("https://dl.delivery.mp.microsoft.com/pkg", digest) + "</Body></Envelope>";
            BedrockFe3Client nonTluClient = new BedrockFe3Client(new StubHandler(HttpStatusCode.OK, nonTlu));
            BedrockException nonTluError = await Assert.ThrowsAsync<BedrockException>(
                () => nonTluClient.ResolveAsync(UpdateId, 1, CancellationToken.None));
            Assert.Equal(BedrockErrorCode.NoPackageUrl, nonTluError.Code);
        }

        [Fact]
        public async Task ResolveThrowsFe3FailedWithFaultReasonOnHttp500()
        {
            string fault = "<s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\"><s:Body><s:Fault>" +
                "<s:Code><s:Subcode><s:Value>w:Client</s:Value></s:Subcode></s:Code>" +
                "<s:Reason><s:Text>Specified update was not found</s:Text></s:Reason>" +
                "</s:Fault></s:Body></s:Envelope>";
            BedrockFe3Client client = new BedrockFe3Client(new StubHandler(HttpStatusCode.InternalServerError, fault));

            BedrockException error = await Assert.ThrowsAsync<BedrockException>(
                () => client.ResolveAsync(UpdateId, 1, CancellationToken.None));

            Assert.Equal(BedrockErrorCode.Fe3Failed, error.Code);
            Assert.Contains("Specified update was not found", error.Detail);
            Assert.True(error.Detail.Length <= 160);
        }

        [Fact]
        public async Task ResolveRejectsInvalidUpdateId()
        {
            BedrockFe3Client client = new BedrockFe3Client(new StubHandler(HttpStatusCode.OK, "<Envelope />"));
            BedrockException error = await Assert.ThrowsAsync<BedrockException>(
                () => client.ResolveAsync("not-a-guid", 1, CancellationToken.None));
            Assert.Equal(BedrockErrorCode.InvalidUpdateId, error.Code);
        }

        private static string Location(string url, string digest)
        {
            return "<FileLocation><Url>" + url + "</Url><FileDigest>" + digest + "</FileDigest></FileLocation>";
        }

        private sealed class StubHandler : HttpMessageHandler
        {
            private readonly HttpStatusCode _status;
            private readonly string _body;

            public StubHandler(HttpStatusCode status, string body)
            {
                _status = status;
                _body = body;
            }

            public string LastContentType { get; private set; }
            public string LastBody { get; private set; }
            public bool HadSoapAction { get; private set; }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                LastContentType = request.Content == null || request.Content.Headers.ContentType == null
                    ? null
                    : request.Content.Headers.ContentType.ToString();
                LastBody = request.Content == null ? null : await request.Content.ReadAsStringAsync();
                HadSoapAction = request.Headers.Contains("SOAPAction");
                return new HttpResponseMessage(_status)
                {
                    Content = new StringContent(_body, Encoding.UTF8, "application/soap+xml"),
                };
            }
        }
    }
}
