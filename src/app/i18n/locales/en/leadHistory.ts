// A lead's History card: who changed what on the lead, from what to what, and when.
//
// The field names follow the keys the server records a change under (AuditTrail.cs): the
// property in camelCase, a link by what it points at ("owner", "company"), and the steps of
// the sales pipeline as "pipeline.<step>". A field with no key here still reads, spelled out
// from its key ("communicationLanguage" shows "Communication language"), so a field the
// server starts recording shows before anyone names it.
import type { Message } from '../../format';

export const leadHistory = {
  'leadHistory.title': 'History',
  'leadHistory.listLabel': 'Changes to this lead, newest first',
  'leadHistory.empty': 'No changes recorded yet.',
  'leadHistory.emptyHint': 'Each change to this lead shows here: who made it, and when.',
  'leadHistory.loadFailed': 'The history could not be loaded.',
  'leadHistory.showMore': 'Show more',
  'leadHistory.created': 'Lead created',
  'leadHistory.converted': 'Converted',
  'leadHistory.system': 'Automatic',
  'leadHistory.fieldColon': '{field}:',
  'leadHistory.emptyValue': 'empty',

  'leadHistory.field.name': 'Name',
  'leadHistory.field.email': 'Email',
  'leadHistory.field.phone': 'Phone',
  'leadHistory.field.company': 'Company',
  'leadHistory.field.source': 'Source',
  'leadHistory.field.status': 'Status',
  'leadHistory.field.owner': 'Owner',
  'leadHistory.field.referredBy': 'Referred by',
  'leadHistory.field.description': 'Description',
  'leadHistory.field.lifecycleStage': 'Stage',
  'leadHistory.field.jobTitle': 'Job title',
  'leadHistory.field.country': 'Country',
  'leadHistory.field.industry': 'Industry',
  'leadHistory.field.companySize': 'Company size',
  'leadHistory.field.queue': 'Queue',
  'leadHistory.field.territory': 'Territory',
  'leadHistory.field.score': 'Score',
  'leadHistory.field.kind': 'Person or establishment',
  'leadHistory.field.establishmentType': 'Kind of establishment',
  'leadHistory.field.addressLine': 'Address',
  'leadHistory.field.postalCode': 'Postcode',
  'leadHistory.field.city': 'City',
  'leadHistory.field.website': 'Website',
  'leadHistory.field.seats': 'Seats',
  'leadHistory.field.contactPersonName': 'Contact person',
  'leadHistory.field.contactPersonRole': 'Contact person’s role',
  'leadHistory.field.contactPersonEmail': 'Contact person’s email',
  'leadHistory.field.contactPersonPhone': 'Contact person’s phone',
  'leadHistory.field.pipelineState': 'Pipeline',

  'leadHistory.field.pipeline.outreachStatus': 'Outreach',
  'leadHistory.field.pipeline.outreachDate': 'Contact date',
  'leadHistory.field.pipeline.contactOutcome': 'Outcome of the contact',
  'leadHistory.field.pipeline.meetingDate': 'Meeting date',
  'leadHistory.field.pipeline.meetingAttended': 'Came to the meeting',
  'leadHistory.field.pipeline.stillInterested': 'Still interested',
  'leadHistory.field.pipeline.contractStatus': 'Contract',
  'leadHistory.field.pipeline.contractSentDate': 'Contract sent on',
  'leadHistory.field.pipeline.contractSigned': 'Signature',
  'leadHistory.field.pipeline.signatureDate': 'Signed on',
  'leadHistory.field.pipeline.depositStatus': 'Deposit',
  'leadHistory.field.pipeline.depositPaid': 'Deposit paid',
  'leadHistory.field.pipeline.paymentDate': 'Paid on',
  'leadHistory.field.pipeline.dropoutReason': 'Reason for dropping out',
  'leadHistory.field.pipeline.dropoutReasonOther': 'Reason for dropping out (details)',
  'leadHistory.field.pipeline.dropoutReasonPhase': 'Dropped out at step',
  'leadHistory.field.pipeline.rejectionReason': 'Reason for declining',
  'leadHistory.field.pipeline.rejectionReasonOther': 'Reason for declining (details)',

  'leadHistory.kind.person': 'Person',
  'leadHistory.kind.establishment': 'Establishment',
} satisfies Record<string, Message>;
