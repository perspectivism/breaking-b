using System.Collections.Frozen;
using System.Globalization;
using System.Text.RegularExpressions;

namespace BreakingB.Engine;

/// <summary>Why something is as it is: a code from the catalog, and what to fill into its text.</summary>
public sealed partial record Reason
{
    public Reason(string code, params (string Name, string Value)[] details)
    {
        Code = code;
        Details = details.ToFrozenDictionary(d => d.Name, d => d.Value);
    }

    public string Code { get; }

    public IReadOnlyDictionary<string, string> Details { get; }

    /// <summary>In plain language, always from the catalog (RES-04).</summary>
    public string Text => Placeholder().Replace(Definition.Text, m => Details.GetValueOrDefault(m.Groups[1].Value, m.Value));

    public ReasonDefinition Definition => ReasonCatalog.All[Code];

    public bool Equals(Reason? other) => other is not null && Code == other.Code && Text == other.Text;

    public override int GetHashCode() => Code.GetHashCode(StringComparison.Ordinal);

    internal static string Day(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Line IDs in words, in line order: "2", "2 and 3", "2, 3 and 4".</summary>
    internal static string Ids(IEnumerable<string> ids)
    {
        var list = ids.Distinct().OrderBy(id => int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : int.MaxValue)
            .ThenBy(id => id, StringComparer.Ordinal).ToList();
        return list.Count <= 1 ? string.Concat(list) : $"{string.Join(", ", list.Take(list.Count - 1))} and {list[^1]}";
    }

    /// <summary>"line 2", "lines 2 and 3", "lines 2, 3 and 4"; capitalized to start a sentence; empty for none.</summary>
    internal static string Lines(IEnumerable<string> ids, bool capital = false)
    {
        var list = ids.Distinct().ToList();
        var word = (capital ? "L" : "l") + (list.Count == 1 ? "ine" : "ines");
        return list.Count == 0 ? "" : $"{word} {Ids(list)}";
    }

    /// <summary>The lines a line depends on, which have no estimate.</summary>
    public static Reason LinkedUnavailable(IEnumerable<string> ids)
    {
        var list = ids.Distinct().ToList();
        return new(ReasonCodes.LinkedLineUnavailable, ("lines", Lines(list)), ("is", list.Count == 1 ? "is" : "are"));
    }

    [GeneratedRegex(@"\{(\w+)\}")]
    private static partial Regex Placeholder();
}

/// <param name="Text">With the names of details in braces.</param>
/// <param name="Summary">The text without details, where <paramref name="Text"/> has them: for counts of many lines.</param>
/// <param name="AppliesTo">What can carry it.</param>
/// <param name="NextSteps">The next steps that can help, when they are available.</param>
/// <param name="AnotherDate">Whether data for another date could help (ENG-12).</param>
public sealed record ReasonDefinition(string Code, string Text, IReadOnlyList<string> AppliesTo, IReadOnlyList<string> NextSteps, bool AnotherDate = false, string? Summary = null);

/// <summary>Every reason, in one catalog (RES-04), built in from data/rules/reason-codes.json.</summary>
public static class ReasonCatalog
{
    public static FrozenDictionary<string, ReasonDefinition> All { get; } =
        EmbeddedData.Read<ReasonFile>("reason-codes.json").Reasons.ToFrozenDictionary(r => r.Code);

    private sealed record ReasonFile(List<ReasonDefinition> Reasons);
}

/// <summary>The codes in the catalog.</summary>
public static class ReasonCodes
{
    public const string AddOnCodeContractor = "add_on_code_contractor";
    public const string AddOnCodeListed = "add_on_code_listed";
    public const string AddOnCodeSomeListed = "add_on_code_some_listed";
    public const string AddOnContractorPrimary = "add_on_contractor_primary";
    public const string AddOnPrimaryDenied = "add_on_primary_denied";
    public const string AddOnWithPrimary = "add_on_with_primary";
    public const string AddOnWithoutPrimary = "add_on_without_primary";
    public const string AdjustmentsNotInterpreted = "adjustments_not_interpreted";
    public const string AllowedNotReported = "allowed_not_reported";
    public const string AmountUnavailable = "amount_unavailable";
    public const string AmountsDifferBothWays = "amounts_differ_both_ways";
    public const string AnesthesiaSupervised = "anesthesia_supervised";
    public const string AnesthesiaTimeUnconfirmed = "anesthesia_time_unconfirmed";
    public const string AnesthesiaWithoutTime = "anesthesia_without_time";
    public const string AnotherInsurerPaidFirst = "another_insurer_paid_first";
    public const string AreaWageIndex = "area_wage_index";
    public const string AscFinalRuleRates = "asc_final_rule_rates";
    public const string AscQualityMissed = "asc_quality_missed";
    public const string AssistantDocumentation = "assistant_documentation";
    public const string AssumedAlone = "assumed_alone";
    public const string Assumes = "assumes";
    public const string BeforeEdits = "before_edits";
    public const string BeforeFirstRelease = "before_first_release";
    public const string BetweenAlternatives = "between_alternatives";
    public const string BetweenQualifyingRates = "between_qualifying_rates";
    public const string BloodDeductible = "blood_deductible";
    public const string ByReport = "by_report";
    public const string CbsaFromZip = "cbsa_from_zip";
    public const string ChangedInAdjudication = "changed_in_adjudication";
    public const string ChargeAbove = "charge_above";
    public const string ChargeAboveLimiting = "charge_above_limiting";
    public const string ChargeBelow = "charge_below";
    public const string ChargeBelowUncapped = "charge_below_uncapped";
    public const string ChargeEqual = "charge_equal";
    public const string ChargeOwed = "charge_owed";
    public const string ChargeZero = "charge_zero";
    public const string ClaimAdjustmentsNotAllocated = "claim_adjustments_not_allocated";
    public const string ClaimAnsweredAgain = "claim_answered_again";
    public const string ClaimDeniedAgain = "claim_denied_again";
    public const string ClaimDeniedWhole = "claim_denied_whole";
    public const string ClaimNumbersShortened = "claim_numbers_shortened";
    public const string ClaimRepeated = "claim_repeated";
    public const string ClaimRepeatedSkipped = "claim_repeated_skipped";
    public const string ClaimsNotLinked = "claims_not_linked";
    public const string CoSurgeryDocumentation = "co_surgery_documentation";
    public const string CodeEnded = "code_ended";
    public const string CodeNotYet = "code_not_yet";
    public const string CodeUnknown = "code_unknown";
    public const string CodeUnknownBefore = "code_unknown_before";
    public const string ConditionallyPackagedKept = "conditionally_packaged_kept";
    public const string ContractorDependent = "contractor_dependent";
    public const string ContractorOppsCap = "contractor_opps_cap";
    public const string ContractorPriced = "contractor_priced";
    public const string CostBased = "cost_based";
    public const string CostReportPayments = "cost_report_payments";
    public const string CptContentDisabled = "cpt_content_disabled";
    public const string CriticalAccessTelehealth = "critical_access_telehealth";
    public const string DeductibleNotTheSame = "deductible_not_the_same";
    public const string Denied = "denied";
    public const string DeniedShareUnknown = "denied_share_unknown";
    public const string DenialExpected = "denial_expected";
    public const string DentalContentDisabled = "dental_content_disabled";
    public const string DeductibleTooLarge = "deductible_too_large";
    public const string DefaultAssignment = "default_assignment";
    public const string DefaultCharge = "default_charge";
    public const string DefaultDeductible = "default_deductible";
    public const string DefaultDeductibleOrder = "default_deductible_order";
    public const string DefaultDeductiblePayee = "default_deductible_payee";
    public const string DefaultPractitioner = "default_practitioner";
    public const string DefaultUnits = "default_units";
    public const string DependsOnLines = "depends_on_lines";
    public const string DeviceOffsetNotApplied = "device_offset_not_applied";
    public const string DiagnosticLinkedRankedLower = "diagnostic_linked_ranked_lower";
    public const string DiscardedDrugUnpaired = "discarded_drug_unpaired";
    public const string DrugNotPayable = "drug_not_payable";
    public const string Drug340BModifierMissing = "drug_340b_modifier_missing";
    public const string Drug340BPaidAtCost = "drug_340b_paid_at_cost";
    public const string Drug340BRateUnknown = "drug_340b_rate_unknown";
    public const string EstimateNotComparable = "estimate_not_comparable";
    public const string FacilityListOnly = "facility_list_only";
    public const string FirstRentalMonths = "first_rental_months";
    public const string HomeVaccineAlone = "home_vaccine_alone";
    public const string HospitalDeductibleOrder = "hospital_deductible_order";
    public const string HospitalNotKnown = "hospital_not_known";
    public const string HospitalPatient = "hospital_patient";
    public const string HpsaBonus = "hpsa_bonus";
    public const string HpsaBonusClaimed = "hpsa_bonus_claimed";
    public const string HpsaBonusUndetermined = "hpsa_bonus_undetermined";
    public const string ImagingLinkedUndetermined = "imaging_linked_undetermined";
    public const string InGlobalPackage = "in_global_package";
    public const string IndividualConsideration = "individual_consideration";
    public const string InformationalAmounts = "informational_amounts";
    public const string InputInvalid = "input_invalid";
    public const string InsulinLimitShared = "insulin_limit_shared";
    public const string LevelOneNotServed = "level_i_not_served";
    public const string LevelOneRowsFiltered = "level_i_rows_filtered";
    public const string LimitingCharge = "limiting_charge";
    public const string LineNotBalanced = "line_not_balanced";
    public const string LineUnavailable = "line_unavailable";
    public const string LinesConflict = "lines_conflict";
    public const string LinkedLineUnavailable = "linked_line_unavailable";
    public const string LocationNotPublished = "location_not_published";
    public const string MatchUncertain = "match_uncertain";
    public const string MatchesEstimate = "matches_estimate";
    public const string MedicareDoesNotPay = "medicare_does_not_pay";
    public const string MedicareSecondary = "medicare_secondary";
    public const string MipsEntered = "mips_entered";
    public const string MipsNotApplied = "mips_not_applied";
    public const string MissingInput = "missing_input";
    public const string MixedDates = "mixed_dates";
    public const string MixedLocations = "mixed_locations";
    public const string ModifierChangedByAdmin = "modifier_changed_by_admin";
    public const string ModifierDenied = "modifier_denied";
    public const string ModifierEnded = "modifier_ended";
    public const string ModifierNotYet = "modifier_not_yet";
    public const string ModifierRuleUnconfirmed = "modifier_rule_unconfirmed";
    public const string ModifierUnknown = "modifier_unknown";
    public const string ModifierUnknownBefore = "modifier_unknown_before";
    public const string ModifiersConflict = "modifiers_conflict";
    public const string ModifiersNotPublished = "modifiers_not_published";
    public const string NotOriginalMedicare = "not_original_medicare";
    public const string OtherModifiersPublished = "other_modifiers_published";
    public const string PartOfVisit = "part_of_visit";
    public const string ProviderTypeMayDiffer = "provider_type_may_differ";
    public const string ProviderTypeNotRead = "provider_type_not_read";
    public const string RemittanceClaimUnread = "remittance_claim_unread";
    public const string ReportedDeductibleTookAll = "reported_deductible_took_all";
    public const string RevenueLineNotPriced = "revenue_line_not_priced";
    public const string RuralAmountOnly = "rural_amount_only";
    public const string MueBothSidesUndetermined = "mue_both_sides_undetermined";
    public const string MueDayDenied = "mue_day_denied";
    public const string MueDayDeniedWithClaims = "mue_day_denied_with_claims";
    public const string MueDayLinked = "mue_day_linked";
    public const string MueDayLinkedUndetermined = "mue_day_linked_undetermined";
    public const string MueDaysDenied = "mue_days_denied";
    public const string MueDaysNeeded = "mue_days_needed";
    public const string MueLimitDays = "mue_limit_days";
    public const string MueLimitDay = "mue_limit_day";
    public const string MueLimitDayClinical = "mue_limit_day_clinical";
    public const string MueLimitLine = "mue_limit_line";
    public const string MueLineDenied = "mue_line_denied";
    public const string MueTableAssumed = "mue_table_assumed";
    public const string MueNotPublished = "mue_not_published";
    public const string NationalAmount = "national_amount";
    public const string NearestPriorRelease = "nearest_prior_release";
    public const string NeedsClaimInformation = "needs_claim_information";
    public const string NeedsReview = "needs_review";
    public const string NegativeAmounts = "negative_amounts";
    public const string NoAmountPublished = "no_amount_published";
    public const string NoCharge = "no_charge";
    public const string NoCommonDate = "no_common_date";
    public const string NoComparableEstimate = "no_comparable_estimate";
    public const string NoCostSharing = "no_cost_sharing";
    public const string NoCostSharingUnassigned = "no_cost_sharing_unassigned";
    public const string NoDataForDate = "no_data_for_date";
    public const string NoDatasetForDateOrSetting = "no_dataset_for_date_or_setting";
    public const string NoEditMatched = "no_edit_matched";
    public const string NoMileageAfterDeath = "no_mileage_after_death";
    public const string NoPaymentSystem = "no_payment_system";
    public const string NoRateListed = "no_rate_listed";
    public const string NoReferenceDate = "no_reference_date";
    public const string NoSeparatePayment = "no_separate_payment";
    public const string NotCoveredIndicator = "not_covered_indicator";
    public const string NotImplementedInRelease = "not_implemented_in_release";
    public const string NotPublishedByCms = "not_published_by_cms";
    public const string NotQpEstimate = "not_qp_estimate";
    public const string ObservationLines = "observation_lines";
    public const string ObservedAfterCutoff = "observed_after_cutoff";
    public const string OppsFinalRuleRates = "opps_final_rule_rates";
    public const string OppsNotPaid = "opps_not_paid";
    public const string PaidAtCost = "paid_at_cost";
    public const string PaidThroughApc = "paid_through_apc";
    public const string PatientResponsibilityUnknown = "patient_responsibility_unknown";
    public const string PaymentCorrected = "payment_corrected";
    public const string PaymentTakenBack = "payment_taken_back";
    public const string PostoperativeShared = "postoperative_shared";
    public const string PotentialOverpayment = "potential_overpayment";
    public const string PotentialUnderpayment = "potential_underpayment";
    public const string PreventiveBecameDiagnostic = "preventive_became_diagnostic";
    public const string PreventiveCodesUnconfirmed = "preventive_codes_unconfirmed";
    public const string PreventiveService = "preventive_service";
    public const string PreventiveSupportUnconfirmed = "preventive_support_unconfirmed";
    public const string PreventiveSupportUnsettled = "preventive_support_unsettled";
    public const string PricedByReport = "priced_by_report";
    public const string PricedClaimUnanswered = "priced_claim_unanswered";
    public const string PricedLineUnmatched = "priced_line_unmatched";
    public const string PricedLinesOnly = "priced_lines_only";
    public const string ProfessionalComponentOnly = "professional_component_only";
    public const string Provisional = "provisional";
    public const string PsfWageIndex = "psf_wage_index";
    public const string PtpBypassed = "ptp_bypassed";
    public const string PtpDenied = "ptp_denied";
    public const string PtpDeniedSameModifier = "ptp_denied_same_modifier";
    public const string PtpDeniedWithoutModifier = "ptp_denied_without_modifier";
    public const string PtpUndetermined = "ptp_undetermined";
    public const string PublishedAsOf = "published_as_of";
    public const string QpEstimate = "qp_estimate";
    public const string RateCodeUnknown = "rate_code_unknown";
    public const string RateMismatch = "rate_mismatch";
    public const string RateNotNeeded = "rate_not_needed";
    public const string RateNotTraceable = "rate_not_traceable";
    public const string RatePartUnknown = "rate_part_unknown";
    public const string RateRulesMissing = "rate_rules_missing";
    public const string ReferenceAmount = "reference_amount";
    public const string ReferenceDateNotEligible = "reference_date_not_eligible";
    public const string ReferenceNonePublished = "reference_none_published";
    public const string ReferenceStatusAsEntered = "reference_status_as_entered";
    public const string ReferenceUnavailable = "reference_unavailable";
    public const string ReferenceYear = "reference_year";
    public const string ReferenceYearDeductible = "reference_year_deductible";
    public const string RemittanceAnswersSkippedClaim = "remittance_answers_skipped_claim";
    public const string RemittanceClaimSkipped = "remittance_claim_skipped";
    public const string RemittanceClaimUnmatched = "remittance_claim_unmatched";
    public const string RemittanceLineUnmatched = "remittance_line_unmatched";
    public const string RentalEnded = "rental_ended";
    public const string ReportedShareExceedsAllowed = "reported_share_exceeds_allowed";
    public const string RequestedDate = "requested_date";
    public const string RequiresClaimHistory = "requires_claim_history";
    public const string RestrictedCoverage = "restricted_coverage";
    public const string ReturnFullValue = "return_full_value";
    public const string ReturnLaterDay = "return_later_day";
    public const string SeparateImagingSession = "separate_imaging_session";
    public const string SettingNeeded = "setting_needed";
    public const string SettingNotListed = "setting_not_listed";
    public const string SettingRarelyPerformed = "setting_rarely_performed";
    public const string SourceAuthorizationMissing = "source_authorization_missing";
    public const string SourceHeld = "source_held";
    public const string StateAmount = "state_amount";
    public const string StillLoading = "still_loading";
    public const string SuppliedRate = "supplied_rate";
    public const string SuppliedRateTotal = "supplied_rate_total";
    public const string SurgeonsFirstClaim = "surgeons_first_claim";
    public const string TechnicalComponentOnly = "technical_component_only";
    public const string UnitsDiffer = "units_differ";
    public const string Unmatched = "unmatched";
    public const string UnusualServices = "unusual_services";
    public const string VisitComplexityAddOnNotPaid = "visit_complexity_add_on_not_paid";
    public const string VisitComplexityNotPaid = "visit_complexity_not_paid";
    public const string VisitComplexityReplaced = "visit_complexity_replaced";
    public const string UnverifiedOnDate = "unverified_on_date";
    public const string ZipNeedsPlusFour = "zip_needs_plus_four";
    public const string ZipPlusFourUnknown = "zip_plus_four_unknown";
    public const string ZipStateDiffers = "zip_state_differs";
    public const string ZipUnknown = "zip_unknown";
    public const string ZipUnknownBefore = "zip_unknown_before";
}
