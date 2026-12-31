using System.Threading;
using System.Threading.Tasks;
using TexasAccountsPortal.Contracts.SalesEntries;

namespace TexasAccountsPortal.Application.Interfaces
{
    public interface ISalesEntriesService
    {
        Task<DashboardSummaryResponse> GetDashboardSummaryAsync(CancellationToken ct);
        Task<PagedResponse<FlightBookingSummaryResponse>> GetFlightBookingsAsync(int page, int pageSize, string? status, string? search, System.DateTime? startDate = null, System.DateTime? endDate = null, CancellationToken ct = default);
        Task<SalesEntryDetailResponse<FlightBookingDetailResponse>?> GetFlightBookingByIdAsync(long id, CancellationToken ct);
        Task<PagedResponse<HotelBookingSummaryResponse>> GetHotelBookingsAsync(int page, int pageSize, string? status, string? search, System.DateTime? startDate = null, System.DateTime? endDate = null, CancellationToken ct = default);
        Task<SalesEntryDetailResponse<HotelBookingDetailResponse>?> GetHotelBookingByIdAsync(long id, CancellationToken ct);
        Task<PagedResponse<VisaApplicationSummaryResponse>> GetVisaApplicationsAsync(int page, int pageSize, string? status, string? search, System.DateTime? startDate = null, System.DateTime? endDate = null, CancellationToken ct = default);
        Task<SalesEntryDetailResponse<VisaApplicationDetailResponse>?> GetVisaApplicationByIdAsync(long id, CancellationToken ct);
        Task<PagedResponse<VfsAppointmentSummaryResponse>> GetVfsAppointmentsAsync(int page, int pageSize, string? status, string? search, System.DateTime? startDate = null, System.DateTime? endDate = null, CancellationToken ct = default);
        Task<SalesEntryDetailResponse<VfsAppointmentDetailResponse>?> GetVfsAppointmentByIdAsync(long id, CancellationToken ct);
        Task<PagedResponse<HolidayPackageSummaryResponse>> GetHolidayPackagesAsync(int page, int pageSize, string? status, string? search, System.DateTime? startDate = null, System.DateTime? endDate = null, CancellationToken ct = default);
        Task<SalesEntryDetailResponse<HolidayPackageDetailResponse>?> GetHolidayPackageByIdAsync(long id, CancellationToken ct);
        Task<PagedResponse<TransportationSummaryResponse>> GetTransportationsAsync(int page, int pageSize, string? status, string? search, System.DateTime? startDate = null, System.DateTime? endDate = null, CancellationToken ct = default);
        Task<SalesEntryDetailResponse<TransportationDetailResponse>?> GetTransportationByIdAsync(long id, CancellationToken ct);
        Task<PagedResponse<OtherServiceSummaryResponse>> GetOtherServicesAsync(int page, int pageSize, string? status, string? search, System.DateTime? startDate = null, System.DateTime? endDate = null, CancellationToken ct = default);
        Task<SalesEntryDetailResponse<OtherServiceDetailResponse>?> GetOtherServiceByIdAsync(long id, CancellationToken ct);
        Task<PagedResponse<HeadSummaryResponse>> GetHeadsAsync(int page, int pageSize, string? search, string? type = null, CancellationToken ct = default);
        Task<PagedResponse<HeadSummaryResponse>> GetHeadsAsync(int page, int pageSize, string? search, string? type, long? salesmanId, CancellationToken ct = default);
        Task<PagedResponse<HeadSummaryResponse>> GetHeadsAsync(int page, int pageSize, string? search, string? type, long? salesmanId, string? sortBy, string? sortOrder, CancellationToken ct = default)
            => GetHeadsAsync(page, pageSize, search, type, salesmanId, ct);
        Task<PagedResponse<HeadSummaryResponse>> GetHeadsAsync(int page, int pageSize, string? search, string? type, long? salesmanId, string? sortBy, string? sortOrder, string? balanceFilter, CancellationToken ct = default)
            => GetHeadsAsync(page, pageSize, search, type, salesmanId, sortBy, sortOrder, balanceFilter, null, null, ct);
        Task<PagedResponse<HeadSummaryResponse>> GetHeadsAsync(int page, int pageSize, string? search, string? type, long? salesmanId, string? sortBy, string? sortOrder, string? balanceFilter, System.DateTime? startDate, System.DateTime? endDate, CancellationToken ct = default)
            => GetHeadsAsync(page, pageSize, search, type, salesmanId, sortBy, sortOrder, ct);
        Task<HeadDetailResponse?> GetHeadByIdAsync(long id, string? type = null, CancellationToken ct = default);
        Task<HeadDetailResponse?> UpdateHeadAsync(long id, UpdateHeadRequest request, long currentUserId, CancellationToken ct = default);
        Task<HeadSummaryStatsResponse> GetHeadsSummaryAsync(long? salesmanId, CancellationToken ct = default);
        Task<HeadSummaryStatsResponse> GetHeadsSummaryAsync(long? salesmanId, System.DateTime? startDate, System.DateTime? endDate, CancellationToken ct = default)
            => GetHeadsSummaryAsync(salesmanId, ct);
        Task<bool> DeleteHeadAsync(long id, CancellationToken ct = default);
        Task<PagedResponse<HeadLedgerEntryResponse>> GetHeadLedgerAsync(long headId, string? type = null, int page = 1, int pageSize = 20, CancellationToken ct = default);
        Task<PagedResponse<LeadSummaryResponse>> GetLeadsAsync(int page, int pageSize, string? status, string? search, CancellationToken ct);
        Task<LeadDetailResponse?> GetLeadByIdAsync(long id, CancellationToken ct);
        Task<PagedResponse<ReceiptSummaryResponse>> GetReceiptsAsync(int page, int pageSize, string? search, System.DateTime? startDate = null, System.DateTime? endDate = null, CancellationToken ct = default);
        Task<PagedResponse<ReceiptSummaryResponse>> GetReceiptsAsync(int page, int pageSize, string? search, System.DateTime? startDate, System.DateTime? endDate, long? headId, CancellationToken ct = default)
            => GetReceiptsAsync(page, pageSize, search, startDate, endDate, ct);
        Task<ReceiptDetailResponse?> GetReceiptByIdAsync(long id, CancellationToken ct);
        Task<ReceiptDetailResponse?> GetReceiptByIdentifierAsync(string identifier, CancellationToken ct);
        Task<ReceiptPendingSummaryResponse> GetReceiptsPendingSummaryAsync(CancellationToken ct = default)
            => Task.FromResult(new ReceiptPendingSummaryResponse(0, 0, 0));
        Task<PagedResponse<AccountsReceiptSummaryDto>> GetAccountsReceiptsAsync(int page, int pageSize, string? search, System.DateTime? startDate = null, System.DateTime? endDate = null, CancellationToken ct = default)
            => GetAccountsReceiptsAsync(page, pageSize, search, startDate, endDate, null, false, ct);
        Task<PagedResponse<AccountsReceiptSummaryDto>> GetAccountsReceiptsAsync(int page, int pageSize, string? search, System.DateTime? startDate, System.DateTime? endDate, string? status, bool includeAllCategories = false, CancellationToken ct = default);
        Task<ReceiptDetailResponse?> GetAccountsReceiptByIdAsync(long id, CancellationToken ct = default);
        Task<System.Collections.Generic.IEnumerable<SalesmanResponse>> GetSalesmenAsync(CancellationToken ct);
        Task<PagedResponse<OpenDealEntryResponse>> GetOpenDealsAsync(int page, int pageSize, string? serviceType = null, string? search = null, long? salesmanId = null, string? paymentStatus = null, System.DateTime? startDate = null, System.DateTime? endDate = null, CancellationToken ct = default);
        Task<PagedResponse<OpenDealEntryResponse>> GetOpenDealsAsync(int page, int pageSize, string? serviceType, string? search, long? salesmanId, string? paymentStatus, System.DateTime? startDate, System.DateTime? endDate, string? dealStatus, CancellationToken ct = default)
            => GetOpenDealsAsync(page, pageSize, serviceType, search, salesmanId, paymentStatus, startDate, endDate, ct);
        Task<OpenDealsSummaryResponse> GetOpenDealsSummaryAsync(string? serviceType = null, string? search = null, long? salesmanId = null, string? paymentStatus = null, System.DateTime? startDate = null, System.DateTime? endDate = null, CancellationToken ct = default);
        Task<OpenDealsSummaryResponse> GetOpenDealsSummaryAsync(string? serviceType, string? search, long? salesmanId, string? paymentStatus, System.DateTime? startDate, System.DateTime? endDate, string? dealStatus, CancellationToken ct = default)
            => GetOpenDealsSummaryAsync(serviceType, search, salesmanId, paymentStatus, startDate, endDate, ct);
        Task<System.Collections.Generic.IEnumerable<SalesmanReportResponse>> GetSalesmenReportAsync(System.DateTime? startDate = null, System.DateTime? endDate = null, CancellationToken ct = default);
        Task<System.Collections.Generic.IEnumerable<SalesmanServiceEntryResponse>> GetSalesmanServiceEntriesAsync(long salesmanId, string? salesmanName = null, System.DateTime? startDate = null, System.DateTime? endDate = null, CancellationToken ct = default);
        Task<System.Collections.Generic.IEnumerable<SalesmanProfitRecordResponse>> GetSalesmanProfitRecordsAsync(long salesmanId, System.DateTime? startDate = null, System.DateTime? endDate = null, CancellationToken ct = default);
        Task UpdatePaymentStatusAsync(string serviceType, long id, string status, long approvedByUserId, long? cashAccountId, string? referenceId, CancellationToken ct);
        Task UpdateBookingProcessingStatusAsync(string serviceType, long id, string status, long userId, bool isMasterAccountant, CancellationToken ct);
        Task UpdateBookingOperationClosedAsync(string serviceType, long id, bool operationClosed, long userId, bool isMasterAccountant, CancellationToken ct);
        Task<string?> UploadVisaDocumentAsync(long id, System.IO.Stream fileStream, string fileName, string contentType, long currentUserId, CancellationToken ct = default)
            => Task.FromResult<string?>(null);
        Task<OperatorCompleteVisaWorkResult> CompleteOperatorVisaWorkAsync(long id, long currentUserId, CancellationToken ct = default)
            => Task.FromResult(new OperatorCompleteVisaWorkResult(false, id, null, string.Empty, 0m, "Not implemented"));
        Task<FinalizeVisaRejectionResult> FinalizeVisaRejectionAsync(
            long id,
            System.IO.Stream? rejectionDocStream,
            string? rejectionDocFileName,
            string? rejectionDocContentType,
            string? note,
            string? refundNote,
            decimal rejectionFee,
            decimal? payableAmount,
            long currentUserId,
            CancellationToken ct = default)
            => Task.FromResult(new FinalizeVisaRejectionResult(false, id, "not_implemented", 0m, 0m, rejectionFee, 0m, 0m, 0m, "Not implemented"));
        Task UpdateReceiptPaymentStatusAsync(long receiptId, string status, long approvedByUserId, long? cashAccountId, string? referenceId, CancellationToken ct)
            => UpdateReceiptPaymentStatusAsync(receiptId, status, approvedByUserId, cashAccountId, null, referenceId, null, null, ct);
        Task UpdateReceiptPaymentStatusAsync(long receiptId, string status, long approvedByUserId, long? cashAccountId, long? bankId, string? referenceId, string? reason = null, string? accountantNarration = null, CancellationToken ct = default);
        Task UpdateAccountsReceiptStatusAsync(long accountsReceiptId, string status, long reviewedByUserId, long? cashAccountId = null, long? bankId = null, string? referenceId = null, string? reason = null, string? accountantNarration = null, CancellationToken ct = default);
        Task<ReceiptDetailResponse> CreateReceiptAsync(CreateAccountsReceiptRequest request, long currentUserId, CancellationToken ct = default);
        Task<AccountsReceiptSummaryDto> RetryAccountsReceiptSyncAsync(long id, long currentUserId, CancellationToken ct = default);
        Task<PagedResponse<SalesmanClientSummaryDto>> GetSalesmanClientsAsync(long salesmanId, string clientType, string? search, int page, int pageSize, CancellationToken ct = default);

        Task<PagedResponse<QuotationSummaryResponse>> GetQuotationsAsync(int page, int pageSize, string? search, string? clientType, long? salesmanId, System.DateTime? startDate = null, System.DateTime? endDate = null, string? status = null, CancellationToken ct = default);
        Task<QuotationDetailResponse?> GetQuotationByIdAsync(string idOrDoc, CancellationToken ct);
        Task<byte[]?> GetQuotationPdfAsync(string idOrDoc, CancellationToken ct);
        Task<bool> UpdateQuotationStatusAsync(string idOrDoc, string status, string? note = null, CancellationToken ct = default);
        Task<bool> AddProfitAdjustmentAsync(SalesmanProfitAdjustmentRequest request, long currentUserId, CancellationToken ct = default);
        Task<IEnumerable<SalesmanProfitAdjustmentHistoryResponse>> GetProfitAdjustmentsAsync(long? salesmanId = null, string? bookingType = null, DateTime? startDate = null, DateTime? endDate = null, CancellationToken ct = default);
        Task<TexasAccountsPortal.Contracts.Reporting.HeadWalletAuditReportResponse> GetHeadWalletAuditAsync(CancellationToken ct = default);
        Task<TexasAccountsPortal.Contracts.Reporting.RetryHeadWalletOutboxResponse> RetryHeadWalletOutboxAsync(TexasAccountsPortal.Contracts.Reporting.RetryHeadWalletOutboxRequest? request = null, CancellationToken ct = default);
        Task<TexasAccountsPortal.Contracts.Reporting.ReconcileHeadWalletResponse> ReconcileHeadWalletAsync(TexasAccountsPortal.Contracts.Reporting.ReconcileHeadWalletRequest request, CancellationToken ct = default);
    }
}

