namespace ComprasMonitor.Domain.Entities;

public sealed class Company
{
    public Guid Id { get; set; }
    public required string Name { get; set; }
    public required string Document { get; set; }

    public ICollection<User> Users { get; set; } = new List<User>();
    public ICollection<Process> Processes { get; set; } = new List<Process>();
}
