// A lead's communication language: on the lead, in the new-lead form, and in the meeting
// invitation's choice of who to send it to.
import type { Message } from '../../format';

export const leadLanguage = {
  'leadLanguage.label': 'Communication language',
  'leadLanguage.defaultOption': '{language} (default)',
  'leadLanguage.hint': 'Emails to them go out in it: the welcome, invitations and, once they join, the club’s emails.',
  'leadLanguage.followsWorkspace': 'Nobody has chosen one for them yet, so it is your workspace’s language.',
  'leadLanguage.saved': 'Communication language saved.',
  'leadLanguage.notSaved': 'The language was not saved.',
  'leadLanguage.onlyFr': 'Goes only to people who read French',
  'leadLanguage.onlyEn': 'Goes only to people who read English',
  'leadLanguage.onlyHint': 'Someone who reads another language never gets a letter in this one. Send it again in their language for them.',
  'leadLanguage.letterIn': 'Letter in',
  'leadLanguage.otherLanguage': { one: '{count} lead reads another language', other: '{count} leads read another language' },
  'leadLanguage.welcomeDefault': 'Leads with no communication language of their own are written to in it too.',
  'leadLanguage.webhookField': 'The language they signed up in: "fr", "en" or "de". Cadence writes to them in it; any other value is ignored.',
  'leadLanguage.reasonOtherLanguage': 'Reads another language',
} satisfies Record<string, Message>;
