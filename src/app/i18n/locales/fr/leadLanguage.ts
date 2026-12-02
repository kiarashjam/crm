import type { leadLanguage as en } from '../en/leadLanguage';
import type { Translation } from '../../catalog';

export const leadLanguage: Translation<typeof en> = {
  'leadLanguage.label': 'Langue de communication',
  'leadLanguage.defaultOption': '{language} (par défaut)',
  'leadLanguage.hint': 'Les e-mails qu’on lui envoie partent dans cette langue : la bienvenue, les invitations et, une fois membre, les e-mails du club.',
  'leadLanguage.followsWorkspace': 'Personne n’en a encore choisi une : c’est la langue de votre espace de travail.',
  'leadLanguage.saved': 'Langue de communication enregistrée.',
  'leadLanguage.notSaved': 'La langue n’a pas été enregistrée.',
  'leadLanguage.onlyFr': 'Envoyée seulement aux personnes qui lisent le français',
  'leadLanguage.onlyEn': 'Envoyée seulement aux personnes qui lisent l’anglais',
  'leadLanguage.onlyHint': 'Une personne qui lit une autre langue ne reçoit jamais une lettre dans celle-ci. Envoyez-la ensuite dans sa langue pour elle.',
  'leadLanguage.letterIn': 'Lettre en',
  'leadLanguage.otherLanguage': { one: '{count} lead lit une autre langue', other: '{count} leads lisent une autre langue' },
  'leadLanguage.welcomeDefault': 'Les leads sans langue de communication propre reçoivent aussi leurs e-mails dans cette langue.',
  'leadLanguage.webhookField': 'La langue dans laquelle la personne s’est inscrite : « fr », « en » ou « de ». Cadence lui écrit dans cette langue ; toute autre valeur est ignorée.',
  'leadLanguage.reasonOtherLanguage': 'Lit une autre langue',
};
