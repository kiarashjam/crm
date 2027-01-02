using ACI.Domain.Entities;

namespace ACI.Infrastructure.Persistence;

/// <summary>
/// Where a workspace keeps data about the people in it, table by table, and what a person's
/// export and erasure do with each (see PersonDataService).
/// </summary>
/// <remarks>
/// <para>
/// Erasure used to remove one row and leave the person everywhere else: the contact made for
/// a lead, the activities, the sent mail, the sequence, the name in the audit trail, the club
/// documents. The only code that knew every place was the merge path. This list is the one
/// place that says where personal data lives; PersonDataInventoryTests fails when a table is
/// added to the model that is in neither list, so a new table cannot quietly keep someone
/// after they were erased.
/// </para>
/// <para>
/// A table in <see cref="AboutPeople"/> is read by the dossier (PersonDossier) and handled by
/// the erasure. One in <see cref="NotAboutPeople"/> holds no data about the people a workspace
/// keeps records of: settings, catalogues, the staff's own accounts, or rows that only name
/// another row.
/// </para>
/// </remarks>
public static class PersonDataInventory
{
    /// <summary>Tables holding data about a person, and what an erasure does with each.</summary>
    public static readonly IReadOnlyDictionary<Type, string> AboutPeople = new Dictionary<Type, string>
    {
        [typeof(Lead)] = "Deleted, with its status history, files and custom fields. An establishment they are only the contact person of stays, without their name, role, email and phone.",
        [typeof(Contact)] = "Deleted, with its files, custom fields and relationships.",
        [typeof(ClubMember)] = "Anonymised: the row stays for the books under the pseudonym; email, phone, notes and links go; the membership is cancelled.",
        [typeof(ClubApplication)] = "Deleted.",
        [typeof(Deal)] = "Anonymised: renamed to the pseudonym, description, contact and files removed; amounts and stages stay for the pipeline's figures.",
        [typeof(Activity)] = "On their records: deleted. On others that mention them: the mention replaced by the pseudonym.",
        [typeof(TaskItem)] = "On their records: deleted.",
        [typeof(TaskComment)] = "On their tasks: deleted.",
        [typeof(LeadStatusEvent)] = "Deleted with the lead.",
        [typeof(OutreachEnrollment)] = "Deleted.",
        [typeof(AutomationFire)] = "For their leads and deals: deleted (the key names the record). For a club record: kept, holding only the record's id, so the rule does not run for it again.",
        [typeof(AutomationRun)] = "About one of their records, or set off with their address: deleted with its log; one still waiting stops.",
        [typeof(AutomationRunStep)] = "Deleted with its run.",
        [typeof(ContactRelationship)] = "Deleted.",
        [typeof(DuplicateDecision)] = "Deleted.",
        [typeof(Contract)] = "Drafts deleted; out for signature voided and anonymised; declined or voided anonymised; signed kept whole as a legal record.",
        [typeof(ContractEvent)] = "With a contract anonymised: its addresses and the person's name removed.",
        [typeof(ContractDeposit)] = "Kept with the books: an amount, its status and the payment provider's ids, under the contract's id (the contract names the person). One not paid yet is cancelled with the contract.",
        [typeof(DealOnboarding)] = "Anonymised.",
        [typeof(MeetingBooking)] = "Deleted with their leads: when, the code and the website's reference of each meeting they booked (its words are on the timeline).",
        [typeof(Attachment)] = "Deleted with their lead, contact or deal.",
        [typeof(CustomFieldValueSet)] = "Deleted (values kept the old way, read-only since they were copied into CustomFieldEntries).",
        [typeof(CustomFieldEntry)] = "Deleted: the values of the workspace's own fields on their leads, contacts, deals and member record.",
        [typeof(RecordTag)] = "Deleted: the tags on their leads, contacts, deals and member record.",
        [typeof(CopyHistoryItem)] = "Deleted.",
        [typeof(Notification)] = "Deleted when it links to or names them.",
        [typeof(OutboundMessage)] = "To them: text and attachments removed, recipient replaced, a queued one cancelled. To others: the mention replaced.",
        [typeof(OutboundAttachment)] = "Deleted with the email to them.",
        [typeof(SentMessage)] = "Text removed and recipient replaced (sent before the outbox).",
        [typeof(InboundEmail)] = "Sender and subject removed.",
        [typeof(MemberMessage)] = "Anonymised; the campaign's totals stay.",
        [typeof(ConsentRecord)] = "Deleted.",
        [typeof(EmailSuppression)] = "Never kept as the address: on request a fingerprint marked erased replaces each row; by the retention settings an unsubscribe, complaint or bounce keeps its reason under a fingerprint.",
        [typeof(AuditEvent)] = "Their name replaced by the pseudonym, and the values their records' edits kept removed; who did what and when stays.",
        [typeof(ClubVisit)] = "Anonymised; kept for the club's figures.",
        [typeof(LoyaltyLedgerEntry)] = "Anonymised; kept for the club's figures.",
        [typeof(ClubHouseAccount)] = "Kept: the account's balance and currency, under the member's id (no name), or the contact's id for a private client's account.",
        [typeof(ClubCharge)] = "Anonymised: amounts, dates and VAT stay (the books, OR art. 958f).",
        [typeof(ClubPayment)] = "Anonymised: amounts and dates stay.",
        [typeof(ClubPaymentAllocation)] = "Kept: amounts between a payment and a charge, no name.",
        [typeof(ClubSubscription)] = "Cancelled and anonymised.",
        [typeof(ClubGiftCard)] = "Their names and address removed; code and balance stay.",
        [typeof(ClubGiftCardTransaction)] = "Their name removed; amounts stay.",
        [typeof(ClubTab)] = "Anonymised.",
        [typeof(ClubTabItem)] = "Kept: what was ordered and its price, on an anonymised tab.",
        [typeof(ClubDonation)] = "Anonymised.",
        [typeof(ClubPaymentReminder)] = "Kept: a charge, a step and a date, under the member's id.",
        [typeof(ClubStatementDelivery)] = "Kept: a period and an amount, under the member's id.",
        [typeof(ClubEventRegistration)] = "Still to come: cancelled. All: anonymised.",
        [typeof(ClubEventInvitation)] = "Deleted: the invitations to the club's events they were sent, with their reply links and answers (a place an answer took is handled with the event's list).",
        [typeof(ClubReservation)] = "Still to come: cancelled. All: anonymised.",
        [typeof(ClubHouseholdMember)] = "Deleted; the household passes to the next person, or goes when empty.",
        [typeof(ClubHousehold)] = "Deleted when nobody is left in it.",
        [typeof(ClubPaymentProfile)] = "Deleted (the saved card).",
        [typeof(ClubOnlinePayment)] = "Anonymised: amounts and the payment provider's ids stay.",
        [typeof(ClubPaymentReference)] = "Kept: a QR reference and an amount, under the member's id.",
        [typeof(ClubBankTransaction)] = "Anonymised: the debtor's name and IBAN removed; amounts and dates stay.",
        [typeof(ClubSale)] = "Anonymised.",
        [typeof(ClubSaleLine)] = "Kept: what was sold and its price.",
        [typeof(ClubMemberCode)] = "Deleted.",
        [typeof(ClubPosTicket)] = "Anonymised; the till's raw data removed.",
        [typeof(ClubDocument)] = "Read-only older records, read as JSON: in one of theirs, names, addresses, phones and notes go; elsewhere a mention is replaced by the pseudonym.",
        [typeof(PersonErasure)] = "The log of erasures itself: numbers, dates and counts, naming nobody.",
        [typeof(MemberPortalAccount)] = "Deleted: when they were invited to the member portal and when they used it.",
        [typeof(MemberPortalSession)] = "Deleted: their member portal sessions end.",
        [typeof(MemberPortalLink)] = "Deleted: sign-in links not yet used stop working.",
        [typeof(ClubMemberRisk)] = "Deleted: their at-risk score and the signs behind it.",
        [typeof(ClubRenewal)] = "Deleted: their renewals and the notes staff wrote on them.",
        [typeof(ClubMemberConcern)] = "Deleted: the complaints and concerns recorded about them.",
        [typeof(ClubReferralBonus)] = "Kept with the books: points or a credit between two members' ids, naming nobody (the credit is on the ledger).",
        [typeof(ClubCorporateNominee)] = "Deleted: the seats they held on companies' corporate memberships (a seat they hold is given up).",
        [typeof(ClubCorporateMembership)] = "The company's: kept. Their contact and address are taken off it where it names them as its billing contact or address.",
        [typeof(ClubPrivateEvent)] = "A private event for them (their contact): kept for the books, the link to them removed and their names taken out of its title and notes.",
        [typeof(ClubPrivateEventGuest)] = "Deleted from private events' guest lists (found by their member record or address).",
    };

    /// <summary>Tables that hold nothing about the people a workspace keeps records of, and why.</summary>
    public static readonly IReadOnlyDictionary<Type, string> NotAboutPeople = new Dictionary<Type, string>
    {
        [typeof(User)] = "Staff accounts: a person's own account, not a record the workspace keeps about someone.",
        [typeof(UserSettings)] = "A staff member's own preferences.",
        [typeof(UserExternalLogin)] = "A staff member's own Google or Microsoft sign-in: the provider's account id and the address it vouched for.",
        [typeof(UserPasskey)] = "A staff member's own passkeys: public keys and the names they gave them.",
        [typeof(AuthChallenge)] = "Sign-in steps in progress, deleted when used or a few minutes after they expire.",
        [typeof(AssistantConnection)] = "A staff member's own permission for Claude to work as them: when it was given and last used, and the hash of a key.",
        [typeof(Organization)] = "The workspace itself.",
        [typeof(OrganizationMember)] = "Staff membership of the workspace.",
        [typeof(OrgSettings)] = "The workspace's settings.",
        [typeof(Invite)] = "Invitations of staff to the workspace.",
        [typeof(JoinRequest)] = "Staff asking to join the workspace.",
        [typeof(Pipeline)] = "Settings: a sales pipeline.",
        [typeof(DealStage)] = "Settings: a pipeline's stages.",
        [typeof(LeadStatus)] = "Settings: lead statuses.",
        [typeof(LeadSource)] = "Settings: lead sources.",
        [typeof(Company)] = "Organisations, not people.",
        [typeof(DealStageChange)] = "A deal's stage history: stages and dates, no person.",
        [typeof(DealLineItem)] = "A deal's products and prices.",
        [typeof(LeadScoringRule)] = "Settings: scoring rules.",
        [typeof(LeadAssignmentRule)] = "Settings: routing rules.",
        [typeof(LeadTerritory)] = "Settings: territories.",
        [typeof(LeadQueue)] = "Settings: queues.",
        [typeof(LeadCaptureForm)] = "Settings: a public capture form.",
        [typeof(LeadOpsSettings)] = "Settings: the response-time target.",
        [typeof(OutreachSequence)] = "Settings: an email sequence.",
        [typeof(OutreachStep)] = "Settings: a sequence's steps.",
        [typeof(Template)] = "Email templates.",
        [typeof(CustomFieldDefinition)] = "Settings: the workspace's own fields.",
        [typeof(Tag)] = "Settings: the workspace's tags, their names and colours.",
        [typeof(SavedView)] = "Staff members' saved filters, orders and columns for a list.",
        [typeof(SavedViewDefault)] = "Which saved view a staff member opens a list with.",
        [typeof(Product)] = "The product catalogue.",
        [typeof(ForecastSnapshot)] = "Forecast totals per assignee (staff) and month.",
        [typeof(AutomationRule)] = "Settings: automation rules.",
        [typeof(OnboardingSettings)] = "Settings: the hand-over to the member portal.",
        [typeof(OnboardingEmailVersion)] = "Settings: the welcome email in one language, wording with placeholders, about no one in particular.",
        [typeof(LeadNewsletter)] = "A newsletter to leads: its subject, filters and counts, written to everyone in it. Each email is an outbox message, handled with the person's.",
        [typeof(MemberPortalSettings)] = "Settings: whether members can sign in to the member portal.",
        [typeof(EmailImage)] = "Images used in the workspace's emails.",
        [typeof(EmailTemplate)] = "The workspace's prepared emails: wording with placeholders, about no one in particular.",
        [typeof(EmailTemplateVersion)] = "A prepared email's subject and text in one language, about no one in particular.",
        [typeof(ClubCatalogItem)] = "The club's price catalogue.",
        [typeof(ClubBillingRun)] = "What a billing run did, in counts.",
        [typeof(ClubEvent)] = "The club's events.",
        [typeof(ClubEventInvitationSend)] = "A send of an event's invitations: the filters that chose the members, the letter staff wrote and the counts. Each member's invitation is a row of its own, handled with the person's.",
        [typeof(ClubResource)] = "The club's bookable rooms and tables.",
        [typeof(ClubApplicationForm)] = "Settings: the public application form.",
        [typeof(ClubPaymentSettings)] = "Settings: payments and the club's bank.",
        [typeof(ClubProviderEvent)] = "Stripe's event ids and types, as received.",
        [typeof(ClubBankImport)] = "A bank file's name and counts.",
        [typeof(ClubPosSettings)] = "Settings: the till connection.",
        [typeof(SalesTeam)] = "Staff teams.",
        [typeof(SalesTeamMember)] = "Staff team members.",
        [typeof(ImportBatch)] = "An import's file name and counts.",
        [typeof(Campaign)] = "A campaign's text and totals, written to everyone in it.",
        [typeof(PrivacySettings)] = "Settings: the controller's identity, the forms' consent and the retention periods.",
        [typeof(RetentionRun)] = "What a retention run removed, in counts.",
        [typeof(AiUsage)] = "How many calls to the language model a workspace (or a staff member, outside any organization) made in a month, and their tokens.",
        [typeof(AssistantSettings)] = "Settings: the assistant's monthly limit and whether morning briefs go out.",
        [typeof(AssistantBrief)] = "When a staff member's morning brief went out, and how many things it listed. Its words are in the notification and the email it became, which an erasure handles.",
        [typeof(RecapSubscription)] = "Settings: which staff members receive the recap emails, and how often.",
        [typeof(RecapSend)] = "When a staff member's recap email for a period went out. Its words, which name nobody but the top referrers, are in the outbox message it became, which an erasure handles.",
        [typeof(ClubRetentionSettings)] = "Settings: how members' at-risk scores are worked out, the save actions, the referral bonus and the sponsor rule.",
        [typeof(ClubScoringRun)] = "What a scoring run found and did, in counts.",
        [typeof(ClubPrivateEventLine)] = "A private event's menu and services: what, how many and the price.",
        // The platform's own site analytics, not a workspace's records about anyone.
        [typeof(SiteEvent)] = "Visits to cadencee.ai: pages as route templates, clicks, device and browser families, a referring host. The visitor is a hash with a random salt of the day, destroyed the day after, so no row can be found from a name, an address or an account; nothing of the app's signed-in use but sign-ups; deleted after 400 days.",
        [typeof(SiteBotHit)] = "Robots' requests to cadencee.ai, counted per robot and day.",
        [typeof(SiteAnalyticsSalt)] = "Today's and yesterday's random salts of the site analytics' hashes; older ones are deleted.",
        [typeof(SiteAnalyticsDigest)] = "The days the site analytics email went, and to how many admins.",
    };
}
