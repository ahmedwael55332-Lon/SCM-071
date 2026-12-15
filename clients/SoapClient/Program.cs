using System.Text;
using System.Xml.Linq;

var endpoint = args.Length > 0 ? args[0] : "http://localhost:5003/soap/availability";
var validResourceId = args.Length > 1 ? args[1] : "4072-R1";
var invalidResourceId = "4072-R999";
const string soapAction = "\"http://scm-4072.local/soap/availability/IAvailabilitySoapService/GetAvailability\"";

using var http = new HttpClient();

Console.WriteLine($"=== 1. Valid SOAP GetAvailability for '{validResourceId}' ===");
await SendSoapRequestAsync(http, endpoint, soapAction, validResourceId);

Console.WriteLine();
Console.WriteLine($"=== 2. Invalid SOAP GetAvailability for '{invalidResourceId}' (expect SOAP Fault) ===");
await SendSoapRequestAsync(http, endpoint, soapAction, invalidResourceId);

static async Task SendSoapRequestAsync(HttpClient http, string endpoint, string soapAction, string resourceId)
{
    var envelope = $"""
        <?xml version="1.0" encoding="utf-8"?>
        <soapenv:Envelope xmlns:soapenv="http://schemas.xmlsoap.org/soap/envelope/" xmlns:tns="http://scm-4072.local/soap/availability">
          <soapenv:Header/>
          <soapenv:Body>
            <tns:GetAvailability>
              <tns:resourceId>{System.Security.SecurityElement.Escape(resourceId)}</tns:resourceId>
            </tns:GetAvailability>
          </soapenv:Body>
        </soapenv:Envelope>
        """;

    using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
    {
        Content = new StringContent(envelope, Encoding.UTF8, "text/xml")
    };
    req.Headers.Add("SOAPAction", soapAction);

    using var resp = await http.SendAsync(req);
    var body = await resp.Content.ReadAsStringAsync();
    Console.WriteLine($"HTTP Status: {(int)resp.StatusCode} {resp.StatusCode}");
    try
    {
        Console.WriteLine(XDocument.Parse(body).ToString());
    }
    catch
    {
        Console.WriteLine(body);
    }
}
