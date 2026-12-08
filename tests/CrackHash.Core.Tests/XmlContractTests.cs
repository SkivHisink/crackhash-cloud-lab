using System.Text;
using CrackHash.Core.Contracts;
using CrackHash.Core.Contracts.Generated;

namespace CrackHash.Core.Tests;

public class XmlContractTests
{
    [Fact]
    public void ManagerRequest_RoundTrips()
    {
        var request = new CrackHashManagerRequest
        {
            RequestId = "730a04e6-4de9-41f9-9d5b-53b88b17afac",
            PartNumber = 1,
            PartCount = 3,
            Hash = "e2fc714c4727ee9395f324cd2e7f331f",
            MaxLength = 4,
        };
        foreach (var ch in "abc")
        {
            request.Alphabet.Add(ch.ToString());
        }

        var copy = XmlContract.Deserialize<CrackHashManagerRequest>(XmlContract.Serialize(request));

        Assert.Equal(request.RequestId, copy.RequestId);
        Assert.Equal(1, copy.PartNumber);
        Assert.Equal(3, copy.PartCount);
        Assert.Equal(request.Hash, copy.Hash);
        Assert.Equal(4, copy.MaxLength);
        Assert.Equal(["a", "b", "c"], copy.Alphabet);
    }

    [Fact]
    public void WorkerResponse_RoundTrips_WithAndWithoutAnswers()
    {
        var empty = new CrackHashWorkerResponse { RequestId = "r1", PartNumber = 0 };
        var full = new CrackHashWorkerResponse { RequestId = "r2", PartNumber = 2 };
        full.Answers.Add("abcd");

        Assert.Empty(XmlContract.Deserialize<CrackHashWorkerResponse>(XmlContract.Serialize(empty)).Answers);
        Assert.Equal(["abcd"], XmlContract.Deserialize<CrackHashWorkerResponse>(XmlContract.Serialize(full)).Answers);
    }

    [Fact]
    public void Deserialize_RejectsPayloadViolatingSchema()
    {
        const string missingHash = """
            <CrackHashManagerRequest xmlns="urn:crackhash:task:v1">
              <RequestId>r</RequestId><PartNumber>0</PartNumber><PartCount>1</PartCount>
              <MaxLength>4</MaxLength><Alphabet/>
            </CrackHashManagerRequest>
            """;

        Assert.Throws<InvalidDataException>(() => XmlContract.Deserialize<CrackHashManagerRequest>(Encoding.UTF8.GetBytes(missingHash)));
    }

    [Fact]
    public void Deserialize_RejectsWrongMessageType()
    {
        var response = XmlContract.Serialize(new CrackHashWorkerResponse { RequestId = "r", PartNumber = 0 });

        Assert.Throws<InvalidDataException>(() => XmlContract.Deserialize<CrackHashManagerRequest>(response));
    }

    [Fact]
    public void Deserialize_RejectsDtd()
    {
        const string withDtd = """
            <?xml version="1.0"?>
            <!DOCTYPE x [<!ENTITY e "boom">]>
            <CrackHashWorkerResponse xmlns="urn:crackhash:result:v1"><RequestId>&e;</RequestId><PartNumber>0</PartNumber><Answers/></CrackHashWorkerResponse>
            """;

        Assert.Throws<InvalidDataException>(() => XmlContract.Deserialize<CrackHashWorkerResponse>(Encoding.UTF8.GetBytes(withDtd)));
    }
}
