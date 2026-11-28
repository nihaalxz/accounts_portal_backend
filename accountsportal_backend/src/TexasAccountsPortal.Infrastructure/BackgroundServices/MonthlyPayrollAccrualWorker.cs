using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TexasAccountsPortal.Application.Interfaces;
using TexasAccountsPortal.Contracts.Payroll;
using TexasAccountsPortal.Domain.Common;
using TexasAccountsPortal.Infrastructure.Services;

namespace TexasAccountsPortal.Infrastructure.BackgroundServices;

/// <summary>
/// Automatically posts monthly salary accruals to active staff salary wallets according to the configured schedule (AST).
/// Uses idempotent (SalaryProfileId, Year, Month) ledger constraints so accruals are never duplicated.
/// </summary>
public sealed class MonthlyPayrollAccrualWorker : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(15);
    private static readonly DateTime FeatureGoLiveMonthStart = new(2026, 11, 1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<MonthlyPayrollAccrualWorker> _logger;

    public MonthlyPayrollAccrualWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<MonthlyPayrollAccrualWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("MonthlyPayrollAccrualWorker started.");

        try
        {
            await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await CheckAndRunScheduledAccrualsAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in MonthlyPayrollAccrualWorker.");
            }

            try
            {
                await Task.Delay(PollInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task CheckAndRunScheduledAccrualsAsync(CancellationToken ct)
    {
        var nowAst = BahrainTime.Now;

        using var scope = _scopeFactory.CreateScope();
        var payrollService = scope.ServiceProvider.GetRequiredService<IPayrollService>();
        var schedule = await payrollService.GetPayrollScheduleAsync(ct);

        if (!schedule.AutoAccrualEnabled)
        {
            return;
        }

        var prevMonthDate = new DateTime(nowAst.Year, nowAst.Month, 1).AddMonths(-1);
        var currentMonthDate = new DateTime(nowAst.Year, nowAst.Month, 1);

        foreach (var targetMonth in new[] { prevMonthDate, currentMonthDate })
        {
            if (targetMonth < FeatureGoLiveMonthStart)
            {
                continue;
            }

            var triggerAst = PayrollService.ComputeScheduledTriggerAst(
                targetMonth.Year,
                targetMonth.Month,
                schedule.UseLastDayOfMonth,
                schedule.AccrualDayOfMonth,
                schedule.AccrualHourAst);

            if (nowAst >= triggerAst)
            {
                var res = await payrollService.RunMonthlyAccrualAsync(
                    new RunMonthlyAccrualRequest(targetMonth.Month, targetMonth.Year),
                    actorUserId: 1L,
                    ct);
                if (res.AccruedCount > 0)
                {
                    _logger.LogInformation(
                        "MonthlyPayrollAccrualWorker accrued {Count} profiles for {Month}/{Year} (Total: {Total:0.000} BHD).",
                        res.AccruedCount, res.PayrollMonth, res.PayrollYear, res.TotalAccruedAmount);
                }
            }
        }
    }
}
