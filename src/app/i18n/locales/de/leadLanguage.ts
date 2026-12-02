import type { leadLanguage as en } from '../en/leadLanguage';
import type { Translation } from '../../catalog';

export const leadLanguage: Translation<typeof en> = {
  'leadLanguage.label': 'Kommunikationssprache',
  'leadLanguage.defaultOption': '{language} (Standard)',
  'leadLanguage.hint': 'E-Mails an die Person gehen in dieser Sprache hinaus: die Begrüssung, Einladungen und, sobald sie Mitglied ist, die E-Mails des Clubs.',
  'leadLanguage.followsWorkspace': 'Noch niemand hat eine gewählt, also gilt die Sprache Ihres Arbeitsbereichs.',
  'leadLanguage.saved': 'Kommunikationssprache gespeichert.',
  'leadLanguage.notSaved': 'Die Sprache wurde nicht gespeichert.',
  'leadLanguage.onlyFr': 'Geht nur an Personen, die Französisch lesen',
  'leadLanguage.onlyEn': 'Geht nur an Personen, die Englisch lesen',
  'leadLanguage.onlyHint': 'Wer eine andere Sprache liest, erhält nie einen Brief in dieser. Senden Sie ihn danach in ihrer Sprache an diese Personen.',
  'leadLanguage.letterIn': 'Brief auf',
  'leadLanguage.otherLanguage': { one: '{count} Lead liest eine andere Sprache', other: '{count} Leads lesen eine andere Sprache' },
  'leadLanguage.welcomeDefault': 'Leads ohne eigene Kommunikationssprache erhalten ihre E-Mails ebenfalls in dieser Sprache.',
  'leadLanguage.webhookField': 'Die Sprache, in der sich die Person angemeldet hat: «fr», «en» oder «de». Cadence schreibt ihr in dieser Sprache; jeder andere Wert wird ignoriert.',
  'leadLanguage.reasonOtherLanguage': 'Liest eine andere Sprache',
};
