using RunbookMcp.Core;

namespace RunbookMcp.Tests;

public class ClientIsolationTests
{
    private readonly KnowledgeBase _kb = TestData.KnowledgeBase;

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Search_without_client_is_rejected(string? client)
    {
        var ex = Assert.Throws<ClientAccessException>(() => _kb.SearchRunbooks(client, "backup"));
        Assert.Contains("client ID is required", ex.Message);
    }

    [Fact]
    public void Unknown_client_is_rejected()
    {
        Assert.Throws<ClientAccessException>(() => _kb.FindSimilarTickets("not-a-client", "outlook"));
    }

    [Fact]
    public void Runbook_search_only_returns_the_requested_clients_runbooks()
    {
        // "firewall" and "VPN" only appear in the law office's data.
        var dental = _kb.SearchRunbooks("dental-clinic", "firewall vpn admin access", 20);
        Assert.All(dental, hit => Assert.StartsWith("dental-", hit.RunbookId));

        var law = _kb.SearchRunbooks("law-office", "backup nas restore x-ray", 20);
        Assert.All(law, hit => Assert.StartsWith("law-", hit.RunbookId));
    }

    [Fact]
    public void Ticket_search_only_returns_the_requested_clients_tickets()
    {
        var dental = _kb.FindSimilarTickets("dental-clinic", "vpn sign-in error firewall", 20);
        Assert.All(dental, hit => Assert.StartsWith("DC-", hit.TicketId));

        var law = _kb.FindSimilarTickets("law-office", "outlook sync shared mailbox x-ray", 20);
        Assert.All(law, hit => Assert.StartsWith("HL-", hit.TicketId));
    }

    [Fact]
    public void Cannot_read_another_clients_runbook_by_id()
    {
        var ex = Assert.Throws<ClientAccessException>(
            () => _kb.GetRunbookSection("dental-clinic", "law-firewall-network"));
        Assert.Contains("not found for client 'dental-clinic'", ex.Message);
    }

    [Theory]
    [InlineData("../law-office/runbooks/firewall-and-network")]
    [InlineData("..\\..\\clients.json")]
    [InlineData("/etc/passwd")]
    [InlineData("dental-backup-setup/../../x")]
    public void Path_tricks_in_runbook_id_are_rejected(string runbookId)
    {
        var ex = Assert.Throws<ClientAccessException>(
            () => _kb.GetRunbookSection("dental-clinic", runbookId));
        Assert.Contains("not a valid runbook ID", ex.Message);
    }

    [Fact]
    public void Client_ids_are_matched_without_regard_to_case()
    {
        var hits = _kb.SearchRunbooks("Dental-Clinic", "backup");
        Assert.NotEmpty(hits);
    }
}
