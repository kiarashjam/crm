// The invitation written in plain words rather than HTML, and made into the club's
// "Invitation" (the designer's newsletter V04): the logo on a cream card in a thin green frame,
// the cover photo, a title that ends in coral italics, two photos, then a green block with a
// coral badge across its top edge, the founding offer, the button and a QR code, and a green
// footer with the monogram.
//
// The HTML is the designer's, kept as delivered: its tables, its inline styles, its phone
// layout and its Outlook parts (<!--[if mso]>) are what make it read the same in Gmail and in
// Outlook, so none of it is tidied away. Only what must differ does: the words and the images
// come from here, the button and the QR code go to {{bookingUrl}}, and there is no unsubscribe
// line, because the server adds its own under every letter.
//
// What is written here is the letter's words and its images; the HTML is made from them. The
// server fills in each lead's {{fields}} (their name, their booking link, the workspace's name)
// and renders it; nothing here is filled in.
//
// A workspace can save its letter (both languages and the images) for the next person to
// start from: the last part of this file writes that and reads it back.

import type { NewsletterLanguage } from '@/app/api/leadNewsletter';

export interface LetterImages {
  /** The logo at the top: a dark one, it sits on the cream card. */
  logo: string | null;
  /** The photo under it, across the card. */
  cover: string | null;
  /** Up to two photos side by side, under the introduction; one alone spans the card. */
  photos: string[];
  /** The monogram in the green footer: a light one. */
  monogram: string | null;
  /** The QR code beside the button. A picture, the same for everyone: of the booking page's address. */
  qr: string | null;
}

export interface Letter {
  /** The hidden line an inbox shows after the subject. */
  preheader: string;
  /** The small coral capitals under the logo. */
  kicker: string;
  /** The title, and the words after it in coral italics, on one line. */
  title: string;
  accent: string;
  /** The introduction; a blank line starts a new paragraph. */
  message: string;
  /** The coral badge across the green block's top edge. Empty: none, and the block starts with a plain edge. */
  badge: string;
  /** The green block: its small capitals, then its title and the words after it in lavender italics. */
  boxKicker: string;
  /** Ended with a new line, the lavender words go on a line of their own. */
  boxTitle: string;
  boxAccent: string;
  boxText: string;
  /** One per line, up to three, each after a coral ✦. */
  points: string;
  /** The sentence above the button. */
  meet: string;
  button: string;
  /** Under the QR code. */
  qrCaption: string;
  closing: string;
  signature: string;
  /** The footer's lines, one per line; the site's link follows the last. */
  footer: string;
  /** Why they receive it, on its own line under them. */
  footerNote: string;
  images: LetterImages;
}

/** The letter's words: all of it but its images. */
export type LetterWords = Omit<Letter, 'images'>;

export const NO_IMAGES: LetterImages = { logo: null, cover: null, photos: [], monogram: null, qr: null };

/**
 * The designer's words, in each language. Where they named the club, the workspace's name is
 * left for the server to fill in. The small capitals are written in ordinary case and set in
 * capitals by the letter, so that an accent typed is an accent shown.
 */
const DEFAULT_WORDS: Record<NewsletterLanguage, LetterWords> = {
  fr: {
    preheader: 'À La Croix-sur-Lutry, un nouveau club privé prend forme. Le cercle des membres fondateurs est presque complet.',
    kicker: 'Club privé',
    title: 'Le {{workspace}}',
    accent: 'arrive.',
    message:
      'À La Croix-sur-Lutry, un nouveau club privé prend forme, avec une ouverture prévue en 2028 : '
      + 'un lieu dédié au bien-être, aux belles rencontres et à l’art de vivre.',
    badge: 'Avant le nouvel an',
    boxKicker: 'Devenir membre fondateur',
    // The new line at its end: "est presque complet." on a line of its own, as the designer set it.
    boxTitle: 'Le cercle fondateur\n',
    boxAccent: 'est presque complet.',
    boxText:
      'Il ne reste que quelques places. En nous rejoignant dès maintenant, vous bénéficiez des conditions réservées '
      + 'aux membres fondateurs, avant la hausse des tarifs d’adhésion prévue en début d’année.',
    points: 'Places limitées\nTarifs fondateurs\nAvantages exclusifs',
    meet: 'Rencontrez notre équipe pour une présentation personnalisée, découvrez le club et devenez membre fondateur.',
    button: 'Prendre rendez-vous',
    qrCaption: 'Scannez pour\nréserver',
    closing: 'Au plaisir de vous rencontrer et de vous en dire davantage sur ce projet passionnant.',
    signature: '— L’équipe {{workspace}}',
    footer: '{{workspace}} · La Croix-sur-Lutry · Vaud, Suisse\nExploité par BonApp Group SA',
    // "e-mail" with a hyphen that does not break (U+2011), as the designer wrote it.
    footerNote: 'Vous recevez cet e‑mail à la suite de votre inscription sur pavillon46.ch.',
  },
  en: {
    preheader: "In La Croix-sur-Lutry, a new private members' club is taking shape. The founding circle is almost complete.",
    kicker: "Private members' club",
    title: '{{workspace}}',
    accent: 'is coming.',
    message:
      "In La Croix-sur-Lutry, a new private members' club is taking shape, opening in 2028 — "
      + 'a place devoted to wellness, good company and the art of living well.',
    badge: 'Before the new year',
    boxKicker: 'Founding membership',
    boxTitle: 'The founding circle is',
    boxAccent: 'almost complete.',
    boxText: 'A small number of founding places remain. Those who join now secure founding conditions before membership prices rise in the new year.',
    points: 'Limited places\nFounding rates\nFounding member benefits',
    meet: 'Meet our team for a private conversation, discover the club and become a founding member.',
    button: 'Book a meeting',
    qrCaption: 'Scan to book',
    closing: 'We look forward to meeting you and telling you more about this exciting project.',
    signature: '— The {{workspace}} team',
    footer: '{{workspace}} · La Croix-sur-Lutry · Vaud, Switzerland\nOperated by BonApp Group SA',
    footerNote: 'You are receiving this email because you signed up on pavillon46.ch.',
  },
};

/** Every word of the letter, by name. From the defaults, which their type makes complete. */
export const LETTER_WORDS = Object.keys(DEFAULT_WORDS.en) as (keyof LetterWords)[];

export function letterDefaults(language: NewsletterLanguage, images: LetterImages = NO_IMAGES): Letter {
  return { ...DEFAULT_WORDS[language], images };
}

export function subjectDefault(language: NewsletterLanguage): string {
  return language === 'fr' ? 'Le {{workspace}} arrive.' : '{{workspace}} is coming.';
}

/** What a screen reader says of the QR code: the letter's only sentence that nobody typed. */
const QR_ALT: Record<NewsletterLanguage, string> = {
  fr: 'Code QR : scannez pour prendre rendez-vous',
  en: 'QR code: scan to book a meeting',
};

/** The Invitation's palette. */
const C = {
  page: '#E3DED8',
  card: '#F5F0EA',
  green: '#2C5545',
  coral: '#E8846A',
  lavender: '#9C8EB9',
  /** On the green block: its small capitals, its text, its rule. */
  boxKicker: '#D1D4CC',
  boxText: '#E4E0DA',
  boxRule: '#57776A',
  footerText: '#C0C3BC',
} as const;

const SERIF = "'Cormorant Garamond',Garamond,Baskerville,'Times New Roman',serif";

const escape = (text: string) =>
  text.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');

/** Text as HTML: escaped, **bold** in bold, and a line break where there is one. Fields stay as written. */
const inline = (text: string) =>
  escape(text.trim()).replace(/\*\*(.+?)\*\*/g, '<strong>$1</strong>').replace(/\r?\n/g, '<br>');

/** Text where no markup can go (the page's title, the preview line): escaped, on one line, its ** left out. */
const plain = (text: string) => escape(text.replace(/\*\*/g, '').replace(/\s+/g, ' ').trim());

const has = (text: string) => Boolean(text.trim());

/** Only a web address can be an image: anything else is left out. */
const WEB_ADDRESS = /^https?:\/\/\S+$/i;
const imageUrl = (src: string | null | undefined): string | null =>
  src && WEB_ADDRESS.test(src.trim()) ? escape(src.trim()) : null;

const font = (size: number, line: number, extra = '') =>
  `font-family:${SERIF};font-size:${size}px;line-height:${line}px;${extra}mso-line-height-rule:exactly;`;

/**
 * A title, then its accent in coloured italics on the same line. A title ended with a new line
 * puts the accent on a line of its own: "Le cercle fondateur", then "est presque complet."
 */
const titled = (title: string, accent: string, color: string) => {
  const italics = has(accent) ? `<em style="font-style:italic;color:${color};">${inline(accent)}</em>` : '';
  if (!has(title) || !italics) return inline(title) || italics;
  return `${inline(title)}${/\n\s*$/.test(title) ? '<br>' : ' '}${italics}`;
};

/**
 * What follows the preview line, hidden with it: blank characters that fill the rest of the
 * inbox's line, so the letter's first words do not show up after the ones chosen for it.
 */
const PREHEADER_FILL = '&#8199;&#847;'.repeat(16);

/** The designer's head, as delivered: Outlook's settings and its fallback face, the web font for the others, and the phone layout. */
const HEAD = `<!--[if mso]>
<noscript><xml><o:OfficeDocumentSettings><o:AllowPNG/><o:PixelsPerInch>96</o:PixelsPerInch></o:OfficeDocumentSettings></xml></noscript>
<style>td, th, div, p, a, span, em { font-family: Garamond, 'Times New Roman', serif !important; }</style>
<![endif]-->
<!--[if !mso]><!-->
<link href="https://fonts.googleapis.com/css2?family=Cormorant+Garamond:ital,wght@0,400;0,600;1,400&amp;display=swap" rel="stylesheet">
<!--<![endif]-->
<style>
  :root { color-scheme: light only; supported-color-schemes: light only; }
  html, body { margin: 0 !important; padding: 0 !important; width: 100% !important; }
  * { -ms-text-size-adjust: 100%; -webkit-text-size-adjust: 100%; }
  table, td { mso-table-lspace: 0pt; mso-table-rspace: 0pt; }
  img { -ms-interpolation-mode: bicubic; border: 0; outline: none; text-decoration: none; }
  a { text-decoration: none; }
  a[x-apple-data-detectors] { color: inherit !important; text-decoration: none !important; font-size: inherit !important; font-family: inherit !important; font-weight: inherit !important; line-height: inherit !important; }

  @media screen and (max-width: 620px) {
    .pad-page   { padding: 0 !important; }
    .card       { width: 100% !important; }
    .fluid      { width: 100% !important; max-width: 100% !important; height: auto !important; }
    .col        { width: 48.5% !important; }
    .col-gap    { width: 3% !important; }
    .h1         { font-size: 36px !important; line-height: 40px !important; }
    .h2         { font-size: 31px !important; line-height: 34px !important; }
    .px-intro   { padding-left: 4px !important; padding-right: 4px !important; }
    .px-green   { padding-left: 22px !important; padding-right: 22px !important; }
    .px-close   { padding-left: 8px !important; padding-right: 8px !important; }
    .px-meet    { padding-left: 0 !important; padding-right: 0 !important; }
    .qr-col     { display: none !important; }
    .px-foot    { padding-left: 20px !important; padding-right: 20px !important; }
  }
</style>`;

const TABLE = '<table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0">';

/** A photo across the card, or half of it. No height is written: a photo of another shape keeps its own. */
const photo = (src: string, width: number) =>
  `<img src="${src}" width="${width}" alt="" class="fluid" style="display:block;width:${width}px;max-width:100%;height:auto;border:0;">`;

/** The site named in the footer: the booking page's, without "www.". */
export function siteOf(bookingPageUrl: string | null | undefined): string | null {
  try {
    return bookingPageUrl ? new URL(bookingPageUrl).host.replace(/^www\./i, '') : null;
  } catch {
    return null;
  }
}

/** The email's HTML, made from what was written. Its {{fields}} are the server's to fill in, lead by lead. */
export function buildLetterHtml(letter: Letter, language: NewsletterLanguage, site: string | null = null): string {
  const logo = imageUrl(letter.images.logo);
  const cover = imageUrl(letter.images.cover);
  const photos = letter.images.photos.map(imageUrl).filter((p): p is string => Boolean(p)).slice(0, 2);
  const monogram = imageUrl(letter.images.monogram);
  const qr = imageUrl(letter.images.qr);
  const name = plain(`${letter.title} ${letter.accent}`);
  const paragraphs = letter.message.split(/\r?\n\s*\r?\n/).map((p) => p.trim()).filter(Boolean);
  const points = letter.points.split(/\r?\n/).map((p) => p.trim()).filter(Boolean).slice(0, 3);
  const footer = letter.footer.split(/\r?\n/).map((line) => line.trim()).filter(Boolean);
  const out: string[] = [];
  const add = (...lines: string[]) => out.push(...lines);

  add(
    '<!DOCTYPE html>',
    `<html lang="${language}" xmlns="http://www.w3.org/1999/xhtml" xmlns:v="urn:schemas-microsoft-com:vml" xmlns:o="urn:schemas-microsoft-com:office:office">`,
    '<head>',
    '<meta charset="utf-8">',
    '<meta name="viewport" content="width=device-width, initial-scale=1">',
    '<meta http-equiv="X-UA-Compatible" content="IE=edge">',
    '<meta name="x-apple-disable-message-reformatting">',
    '<meta name="format-detection" content="telephone=no, date=no, address=no, email=no, url=no">',
    '<meta name="color-scheme" content="light only">',
    '<meta name="supported-color-schemes" content="light only">',
    `<title>${name}</title>`,
    HEAD,
    '</head>',
    `<body id="body" style="margin:0;padding:0;background-color:${C.page};">`,
    `<div role="article" aria-roledescription="email"${name ? ` aria-label="${name}"` : ''} lang="${language}" style="background-color:${C.page};">`,
  );
  if (has(letter.preheader)) {
    add(
      '<!-- Inbox preview text (hidden) -->',
      `<div style="display:none;font-size:1px;line-height:1px;max-height:0;max-width:0;opacity:0;overflow:hidden;mso-hide:all;color:${C.page};">${plain(letter.preheader)}${PREHEADER_FILL}</div>`,
    );
  }
  add(
    `<table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" bgcolor="${C.page}" style="background-color:${C.page};">`,
    '<tr>',
    '<td align="center" class="pad-page" style="padding:60px 16px 96px;">',
    '<!--[if mso]><table role="presentation" width="600" align="center" cellpadding="0" cellspacing="0" border="0"><tr><td><![endif]-->',
    `<table role="presentation" class="card" width="600" cellpadding="0" cellspacing="0" border="0" bgcolor="${C.card}" style="width:600px;max-width:600px;margin:0 auto;background-color:${C.card};box-shadow:0 40px 90px -40px rgba(28,40,32,0.42),0 2px 6px rgba(28,40,32,0.05);">`,
    '<tr>',
    '<td style="padding:9px 9px 0 9px;">',
    '<!-- Thin green frame (top, left, right) -->',
    TABLE,
    '<tr>',
    `<td style="border-top:1px solid ${C.green};border-left:1px solid ${C.green};border-right:1px solid ${C.green};padding:0 10px;">`,
    TABLE,
  );

  // The header: the logo, or the workspace's name in its place, then the small capitals and the cover.
  add('<!-- ===== HEADER ===== -->');
  if (logo) {
    add(
      '<tr>',
      '<td align="center" style="padding-top:34px;">',
      `<img src="${logo}" width="304" alt="{{workspace}}" style="display:block;width:304px;max-width:100%;height:auto;border:0;margin:0 auto;">`,
      '</td>',
      '</tr>',
    );
  } else {
    // The left padding is the last letter's spacing, which would otherwise push the name off centre.
    add(`<tr><td align="center" style="padding:34px 0 0 7px;${font(27, 34, `font-weight:400;letter-spacing:7px;text-transform:uppercase;color:${C.green};`)}">{{workspace}}</td></tr>`);
  }
  if (has(letter.kicker)) {
    add(`<tr><td align="center" style="padding-top:15px;${font(10, 14, `font-weight:600;letter-spacing:2.65px;text-transform:uppercase;color:${C.coral};`)}">${inline(letter.kicker)}</td></tr>`);
  }
  if (cover) add('<tr>', '<td style="padding-top:29px;">', photo(cover, 560), '</td>', '</tr>');

  // The introduction: the title, ending in coral italics, and the message.
  add('<!-- ===== INTRO ===== -->');
  if (has(letter.title) || has(letter.accent)) {
    add(`<tr><td align="center" class="h1" style="padding-top:38px;${font(46, 50.6, `font-weight:400;color:${C.green};`)}">${titled(letter.title, letter.accent, C.coral)}</td></tr>`);
  }
  paragraphs.forEach((p, i) => {
    add(`<tr><td align="center" class="px-intro" style="padding:${i === 0 ? 16 : 12}px 50px 0 50px;${font(16.5, 26.9, `font-weight:400;color:${C.green};`)}">${inline(p)}</td></tr>`);
  });

  // The photos: two side by side, on a phone too; one alone spans the card as the cover does.
  if (photos.length === 2) {
    add(
      '<!-- ===== TWO IMAGES ===== -->',
      '<tr>',
      '<td style="padding-top:29.7px;">',
      TABLE,
      '<tr>',
      `<td class="col" width="275" valign="top" style="width:275px;">${photo(photos[0]!, 275)}</td>`,
      '<td class="col-gap" width="10" style="width:10px;font-size:0;line-height:0;">&nbsp;</td>',
      `<td class="col" width="275" valign="top" style="width:275px;">${photo(photos[1]!, 275)}</td>`,
      '</tr>',
      '</table>',
      '</td>',
      '</tr>',
    );
  } else if (photos.length === 1) {
    add('<tr>', '<td style="padding-top:29.7px;">', photo(photos[0]!, 560), '</td>', '</tr>');
  }

  // The green block's rows. Each stands off the one above it by the designer's measure; the
  // first has nothing above it to stand off.
  const box: string[] = [];
  const top = (px: number) => (box.length ? px : 0);
  if (has(letter.boxKicker)) {
    box.push(`<tr><td align="center" style="${font(10, 14, `font-weight:600;letter-spacing:2.6px;text-transform:uppercase;color:${C.boxKicker};`)}">${inline(letter.boxKicker)}</td></tr>`);
  }
  if (has(letter.boxTitle) || has(letter.boxAccent)) {
    box.push(`<tr><td align="center" class="h2" style="padding-top:${top(9)}px;${font(38, 39, `font-weight:400;color:${C.card};`)}">${titled(letter.boxTitle, letter.boxAccent, C.lavender)}</td></tr>`);
  }
  if (has(letter.boxText)) {
    box.push(`<tr><td align="center" style="padding-top:${top(16.75)}px;${font(16.5, 26.9, `font-weight:400;color:${C.boxText};`)}">${inline(letter.boxText)}</td></tr>`);
  }
  if (points.length) {
    // Side by side where there is room, wrapping on a phone: blocks set in a line, with a table
    // around them for Outlook, which does not set blocks in a line.
    const point = (text: string) =>
      `<div style="display:inline-block;vertical-align:top;padding:0 13.1px;${font(15, 24, `font-style:italic;color:${C.card};white-space:nowrap;`)}">`
      + `<span style="font-style:normal;font-size:11px;line-height:10px;letter-spacing:-1px;color:${C.coral};">&#10022;</span> ${inline(text)}</div>`;
    box.push(
      `<tr><td align="center" style="padding-top:${top(20.65)}px;font-size:0;line-height:0;">`,
      '<!--[if mso]><table role="presentation" align="center" cellpadding="0" cellspacing="0" border="0"><tr><td style="padding:0 13px;"><![endif]-->',
      points.map(point).join('<!--[if mso]></td><td style="padding:0 13px;"><![endif]-->'),
      '<!--[if mso]></td></tr></table><![endif]-->',
      '</td></tr>',
    );
  }
  const asks = has(letter.meet) || has(letter.button) || Boolean(qr);
  // The rule between the offer and the asking: only with both to keep apart.
  if (box.length && asks) {
    box.push(
      '<tr>',
      '<td style="padding-top:26.3px;">',
      TABLE,
      `<tr><td height="1" bgcolor="${C.boxRule}" style="height:1px;background-color:${C.boxRule};font-size:1px;line-height:1px;mso-line-height-rule:exactly;">&#8203;</td></tr>`,
      '</table>',
      '</td>',
      '</tr>',
    );
  }
  if (has(letter.meet)) {
    box.push(`<tr><td align="center" class="px-meet" style="padding:${top(28.5)}px 42px 0 42px;${font(16.5, 26.4, `font-weight:400;color:${C.boxText};`)}">${inline(letter.meet)}</td></tr>`);
  }
  if (has(letter.button) || qr) {
    // The button and, beside it, the QR code: each a block set in the line (a table cell for
    // Outlook). Without a QR code there is no second block and no second cell, and the button
    // stays in the middle. A phone hides the code: nobody scans the screen in their hand.
    const blocks: string[] = [];
    if (has(letter.button)) {
      blocks.push([
        '<div style="display:inline-block;vertical-align:middle;padding:0 13px;">',
        '<table role="presentation" cellpadding="0" cellspacing="0" border="0">',
        '<tr>',
        `<td align="center" valign="middle" width="223" height="50" bgcolor="${C.coral}" style="width:223px;height:50px;background-color:${C.coral};">`,
        `<a href="{{bookingUrl}}" target="_blank" style="display:block;width:223px;${font(12, 50, `font-weight:600;letter-spacing:3.35px;text-indent:-1.2px;text-transform:uppercase;color:${C.card};text-decoration:none;text-align:center;`)}">${inline(letter.button)}</a>`,
        '</td>',
        '</tr>',
        '</table>',
        '</div>',
      ].join('\n'));
    }
    if (qr) {
      // One line of caption is set tight under the code, as the designer set "Scan to book", and
      // half a pixel to the left, for the spacing after its last letter; more lines take the room to be read.
      const tight = letter.qrCaption.trim().split(/\r?\n/).length === 1;
      blocks.push([
        '<div class="qr-col" style="display:inline-block;vertical-align:middle;width:92px;padding:0 13px;">',
        `<a href="{{bookingUrl}}" target="_blank" style="text-decoration:none;"><img src="${qr}" width="92" height="92" alt="${escape(QR_ALT[language])}" style="display:block;width:92px;height:92px;border:0;"></a>`,
        ...(has(letter.qrCaption)
          ? [`<div style="padding-top:9px;${font(9, tight ? 9 : 13, `font-weight:600;letter-spacing:2.32px;text-indent:${tight ? '-0.5px' : 0};text-transform:uppercase;color:${C.lavender};white-space:nowrap;text-align:center;`)}">${inline(letter.qrCaption)}</div>`]
          : []),
        '</div>',
      ].join('\n'));
    }
    box.push(
      `<tr><td align="center" style="padding-top:${top(23.7)}px;font-size:0;line-height:0;">`,
      '<!--[if mso]><table role="presentation" align="center" cellpadding="0" cellspacing="0" border="0"><tr><td valign="middle" style="padding:0 13px;"><![endif]-->',
      blocks.join('<!--[if mso]></td><td valign="middle" style="padding:0 13px;"><![endif]-->'),
      '<!--[if mso]></td></tr></table><![endif]-->',
      '</td></tr>',
    );
  }

  if (box.length) {
    const badge = has(letter.badge);
    if (badge) {
      // The badge sits across the block's top edge: beside it, 16px of the card, then the block's first 12px of green.
      const edge = [
        '<td valign="top" style="font-size:0;line-height:0;">',
        TABLE,
        '<tr><td height="16" style="height:16px;font-size:0;line-height:0;mso-line-height-rule:exactly;">&nbsp;</td></tr>',
        `<tr><td height="12" bgcolor="${C.green}" style="height:12px;background-color:${C.green};font-size:0;line-height:0;mso-line-height-rule:exactly;">&nbsp;</td></tr>`,
        '</table>',
        '</td>',
      ];
      add(
        '<!-- ===== BADGE (sits across the top edge of the green block) ===== -->',
        '<tr>',
        '<td style="padding-top:24px;">',
        TABLE,
        '<tr>',
        ...edge,
        // The span's padding is for a badge longer than the designer's: it widens the coral with it, off the words' ends.
        `<td align="center" valign="middle" width="196" height="28" bgcolor="${C.coral}" style="width:196px;height:28px;background-color:${C.coral};${font(10, 28, `font-weight:600;letter-spacing:2.6px;text-transform:uppercase;color:${C.card};white-space:nowrap;`)}"><span style="padding:0 12px;">${inline(letter.badge)}</span></td>`,
        ...edge,
        '</tr>',
        '</table>',
        '</td>',
        '</tr>',
      );
    } else {
      // No badge: the same distance from what is above, and the block starts with a plain edge.
      add('<tr><td height="40" style="height:40px;font-size:0;line-height:0;mso-line-height-rule:exactly;">&nbsp;</td></tr>');
    }
    add(
      '<!-- ===== FOUNDING MEMBERSHIP (green block) ===== -->',
      '<tr>',
      `<td bgcolor="${C.green}" class="px-green" style="background-color:${C.green};padding:${badge ? 33 : 43}px 38px 43px 38px;">`,
      TABLE,
      ...box,
      '</table>',
      '</td>',
      '</tr>',
    );
  }

  // The closing words and the signature. The last of them keeps the card's foot clear of the footer.
  add('<!-- ===== CLOSING ===== -->');
  if (has(letter.closing)) {
    add(`<tr><td align="center" class="px-close" style="padding:38.5px 80px ${has(letter.signature) ? 0 : '36.85px'} 80px;${font(16.5, 26.4, `font-weight:400;color:${C.green};`)}">${inline(letter.closing)}</td></tr>`);
  }
  if (has(letter.signature)) {
    add(`<tr><td align="center" style="padding:${has(letter.closing) ? 9.45 : 38.5}px 0 36.85px 0;${font(19, 30.4, `font-style:italic;font-weight:400;color:${C.green};`)}">${inline(letter.signature)}</td></tr>`);
  }
  if (!has(letter.closing) && !has(letter.signature)) {
    add('<tr><td height="38" style="height:38px;font-size:0;line-height:0;mso-line-height-rule:exactly;">&nbsp;</td></tr>');
  }
  add('</table>', '</td>', '</tr>', '</table>', '</td>', '</tr>');

  // The footer: green, with the monogram (or the workspace's name), where the club is, its site,
  // and why they receive this. No unsubscribe line: the server adds its own under the letter.
  add(
    '<!-- ===== FOOTER ===== -->',
    '<tr>',
    `<td align="center" bgcolor="${C.green}" class="px-foot" style="background-color:${C.green};padding:36px 30px 35px 30px;">`,
  );
  if (monogram) add(`<img src="${monogram}" width="62" alt="{{workspace}}" style="display:block;width:62px;height:auto;border:0;margin:0 auto;">`);
  else add(`<div style="${font(12, 14, `font-weight:600;letter-spacing:4px;text-transform:uppercase;color:${C.card};`)}">{{workspace}}</div>`);
  const small = font(12.5, 20, `font-weight:400;color:${C.footerText};`);
  const siteLink = site ? `<a href="https://${escape(site)}" target="_blank" style="color:${C.footerText};text-decoration:none;">${escape(site)}</a>` : '';
  if (footer.length || siteLink) {
    add(`<div style="padding-top:16px;${small}">${footer.map(inline).join('<br>')}${footer.length && siteLink ? ' &middot; ' : ''}${siteLink}</div>`);
  }
  if (has(letter.footerNote)) add(`<div style="padding-top:1px;${small}">${inline(letter.footerNote)}</div>`);
  add(
    '</td>',
    '</tr>',
    '</table>',
    '<!--[if mso]></td></tr></table><![endif]-->',
    '</td>',
    '</tr>',
    '</table>',
    '</div>',
    '</body>',
    '</html>',
  );
  return out.join('\n');
}

/**
 * The images of the workspace's welcome letter, for an invitation nobody has dressed yet and
 * as suggestions in each picker: the first is the cover, the last (a PNG, or a small one) its
 * logo, and up to two in between the photos. That logo is a light one, made for the welcome
 * letter's green footer, so it goes where the monogram does, on the green: in the header it
 * would not show on the cream. The header's logo and the QR code are the invitation's own.
 * A letter without images gives none.
 */
export function imagesFromHtml(html: string | null | undefined): LetterImages {
  const sources = [...(html ?? '').matchAll(/<img\b[^>]*?\bsrc\s*=\s*["']([^"']+)["'][^>]*>/gi)]
    .map((m) => ({ src: (m[1] ?? '').trim(), tag: m[0] }))
    .filter((i) => /^https?:\/\//i.test(i.src));
  const [cover, ...rest] = sources;
  if (!cover) return NO_IMAGES;
  const last = rest.length ? rest[rest.length - 1] : undefined;
  const height = last ? Number(/\bheight\s*=\s*["']?(\d+)/i.exec(last.tag)?.[1] ?? NaN) : NaN;
  const logo = last && (/\.png(\?|$)/i.test(last.src) || height <= 90) ? last.src : null;
  return {
    ...NO_IMAGES,
    cover: cover.src,
    photos: (logo ? rest.slice(0, -1) : rest).slice(0, 2).map((i) => i.src),
    monogram: logo,
  };
}

/** Whether a letter has any image at all. */
export function hasImages(images: LetterImages): boolean {
  return Boolean(images.logo || images.cover || images.photos.length || images.monogram || images.qr);
}

/** Whether a letter's words are exactly these. */
export function sameWords(letter: LetterWords, words: LetterWords): boolean {
  return LETTER_WORDS.every((key) => letter[key] === words[key]);
}

/** Whether the letter's words are still as they came for that language, so a change of language may rewrite them. */
export function isLetterDefault(letter: Letter, language: NewsletterLanguage): boolean {
  return sameWords(letter, DEFAULT_WORDS[language]);
}

/** The same letter in the other language's words, keeping its images. */
export function inLanguage(letter: Letter, language: NewsletterLanguage): Letter {
  return letterDefaults(language, letter.images);
}

// ── The workspace's saved letter ─────────────────────────────────────────────
//
// What a workspace keeps of its invitation, for the next person who opens the dialog: the
// images, and for each language the subject and every word. The server keeps it as text it
// does not read; this writes that text and reads it back. Read back carefully: it may have
// been written by an older version of this page, or by something else altogether.

/** A language's part of the saved letter: its subject and every word. */
export interface SavedWords extends LetterWords {
  subject: string;
}

export interface SavedLetter {
  images: LetterImages;
  fr: SavedWords;
  en: SavedWords;
}

/** The shape written. Another number is another shape, which this does not read. */
const SAVED_LETTER_VERSION = 2;

/** Only the letter's words, out of something that carries them. */
function pickWords(from: LetterWords): LetterWords {
  const words = {} as LetterWords;
  for (const key of LETTER_WORDS) words[key] = from[key];
  return words;
}

/** The words to save for a language: the letter's, and its subject. */
export function wordsOf(letter: LetterWords, subject: string): SavedWords {
  return { subject, ...pickWords(letter) };
}

/** A language's words as they come, before anyone saves theirs. */
export function defaultWords(language: NewsletterLanguage): SavedWords {
  return wordsOf(DEFAULT_WORDS[language], subjectDefault(language));
}

/** The saved letter in one language: its words there, with the saved images unless others are given. */
export function letterFrom(saved: SavedLetter, language: NewsletterLanguage, images: LetterImages = saved.images): Letter {
  return { ...pickWords(saved[language]), images };
}

/** The text the server keeps. */
export function serialiseSavedLetter(saved: SavedLetter): string {
  return JSON.stringify({
    v: SAVED_LETTER_VERSION,
    images: {
      logo: saved.images.logo,
      cover: saved.images.cover,
      photos: saved.images.photos.slice(0, 2),
      monogram: saved.images.monogram,
      qr: saved.images.qr,
    },
    fr: wordsOf(saved.fr, saved.fr.subject),
    en: wordsOf(saved.en, saved.en.subject),
  });
}

const isRecord = (value: unknown): value is Record<string, unknown> =>
  typeof value === 'object' && value !== null && !Array.isArray(value);

/**
 * The saved letter, read back. Text that is not a letter of this shape reads as none. Within
 * one, a word missing or not text is that language's own; an image that is not a web address
 * is left out.
 */
export function parseSavedLetter(json: string | null | undefined): SavedLetter | null {
  let data: unknown;
  try {
    data = json ? JSON.parse(json) : null;
  } catch {
    return null;
  }
  if (!isRecord(data) || data.v !== SAVED_LETTER_VERSION) return null;
  const root = data;
  const image = (value: unknown) => (typeof value === 'string' && WEB_ADDRESS.test(value.trim()) ? value.trim() : null);
  const kept = isRecord(root.images) ? root.images : {};
  const words = (language: NewsletterLanguage): SavedWords => {
    const part = root[language];
    const typed = isRecord(part) ? part : {};
    const own = defaultWords(language);
    const read = (key: keyof SavedWords): string => {
      const value = typed[key];
      return typeof value === 'string' ? value : own[key];
    };
    const letter = {} as LetterWords;
    for (const key of LETTER_WORDS) letter[key] = read(key);
    return { subject: read('subject'), ...letter };
  };
  return {
    images: {
      logo: image(kept.logo),
      cover: image(kept.cover),
      photos: (Array.isArray(kept.photos) ? kept.photos : []).map(image).filter((p): p is string => Boolean(p)).slice(0, 2),
      monogram: image(kept.monogram),
      qr: image(kept.qr),
    },
    fr: words('fr'),
    en: words('en'),
  };
}
