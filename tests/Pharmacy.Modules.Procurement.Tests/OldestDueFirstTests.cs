using FluentAssertions;
using Pharmacy.Modules.Procurement.Domain;

namespace Pharmacy.Modules.Procurement.Tests;

public class OldestDueFirstTests
{
    [Theory] // FR-05-046, US-05-18-AC1
    [InlineData(600, new[] { 500.0, 300 }, new[] { 500.0, 100 })]
    [InlineData(0.03, new[] { 0.01, 0.01, 0.05 }, new[] { 0.01, 0.01, 0.01 })]
    [InlineData(900, new[] { 500.0, 300 }, new[] { 500.0, 300 })]
    [InlineData(100, new[] { 500.0, 300 }, new[] { 100.0, 0 })]
    [InlineData(0, new[] { 500.0 }, new[] { 0.0 })]
    [InlineData(-5, new[] { 500.0 }, new[] { 0.0 })]
    [InlineData(5, new double[0], new double[0])]
    public void The_amount_goes_to_the_invoices_in_their_order(double amount, double[] outstanding, double[] expected)
        => OldestDueFirst.Allocate((decimal)amount, outstanding.Select(o => (decimal)o)).Should().Equal(expected.Select(e => (decimal)e));
}
