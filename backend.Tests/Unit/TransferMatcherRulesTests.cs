using FluentAssertions;
using MoneyTracker.Models;
using MoneyTracker.Services;
using Xunit;

namespace MoneyTracker.Tests.Unit;

public class TransferMatcherRulesTests
{
    [Fact]
    public void Two_credit_cards_are_never_a_transfer_pair()
    {
        TransferMatcher.CanPair(AccountType.CreditCard, AccountType.CreditCard).Should().BeFalse();
    }

    [Theory]
    [InlineData(AccountType.CreditCard, AccountType.Checking)]
    [InlineData(AccountType.Checking, AccountType.CreditCard)]
    [InlineData(AccountType.Checking, AccountType.Savings)]
    [InlineData(AccountType.CreditCard, AccountType.Loan)]
    public void Other_pairs_can_be_transfers(AccountType a, AccountType b)
    {
        TransferMatcher.CanPair(a, b).Should().BeTrue();
    }
}
