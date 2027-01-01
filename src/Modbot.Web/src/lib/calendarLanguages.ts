/**
 * The languages VRChat's calendar accepts on an event, by VRChat's own code. VRChat refuses any
 * other value. The server keeps the same list in `CalendarLanguages.cs`; a test on each side holds
 * the two together.
 */
export const CALENDAR_LANGUAGES: readonly { code: string; name: string }[] = [
  { code: 'eng', name: 'English' },
  { code: 'spa', name: 'Spanish' },
  { code: 'jpn', name: 'Japanese' },
  { code: 'zho', name: 'Chinese' },
  { code: 'deu', name: 'German' },
  { code: 'fra', name: 'French' },
  { code: 'rus', name: 'Russian' },
  { code: 'por', name: 'Portuguese' },
  { code: 'kor', name: 'Korean' },
  { code: 'pol', name: 'Polish' },
  { code: 'ita', name: 'Italian' },
  { code: 'tha', name: 'Thai' },
  { code: 'nld', name: 'Dutch' },
  { code: 'ara', name: 'Arabic' },
  { code: 'swe', name: 'Swedish' },
  { code: 'nor', name: 'Norwegian' },
  { code: 'tur', name: 'Turkish' },
  { code: 'dan', name: 'Danish' },
  { code: 'mlt', name: 'Maltese' },
  { code: 'ukr', name: 'Ukrainian' },
  { code: 'ind', name: 'Indonesian' },
  { code: 'vie', name: 'Vietnamese' },
  { code: 'ces', name: 'Czech' },
  { code: 'hrv', name: 'Croatian' },
  { code: 'fin', name: 'Finnish' },
  { code: 'ron', name: 'Romanian' },
  { code: 'hun', name: 'Hungarian' },
  { code: 'heb', name: 'Hebrew' },
  { code: 'sfr', name: 'Swiss French' },
  { code: 'ben', name: 'Bengali' },
  { code: 'bul', name: 'Bulgarian' },
  { code: 'cmn', name: 'Mandarin' },
  { code: 'cym', name: 'Welsh' },
  { code: 'ell', name: 'Greek' },
  { code: 'est', name: 'Estonian' },
  { code: 'fil', name: 'Filipino' },
  { code: 'gla', name: 'Scottish Gaelic' },
  { code: 'gle', name: 'Irish' },
  { code: 'hin', name: 'Hindi' },
  { code: 'hmn', name: 'Hmong' },
  { code: 'hye', name: 'Armenian' },
  { code: 'isl', name: 'Icelandic' },
  { code: 'lav', name: 'Latvian' },
  { code: 'lit', name: 'Lithuanian' },
  { code: 'ltz', name: 'Luxembourgish' },
  { code: 'mar', name: 'Marathi' },
  { code: 'mkd', name: 'Macedonian' },
  { code: 'msa', name: 'Malay' },
  { code: 'sco', name: 'Scots' },
  { code: 'slk', name: 'Slovak' },
  { code: 'slv', name: 'Slovenian' },
  { code: 'tel', name: 'Telugu' },
  { code: 'mri', name: 'Maori' },
  { code: 'wuu', name: 'Wu Chinese' },
  { code: 'yue', name: 'Cantonese' },
  { code: 'tws', name: 'Taiwanese Sign Language' },
  { code: 'asf', name: 'Australian Sign Language' },
  { code: 'ase', name: 'American Sign Language' },
  { code: 'bfi', name: 'British Sign Language' },
  { code: 'nzs', name: 'New Zealand Sign Language' },
  { code: 'jsl', name: 'Japanese Sign Language' },
  { code: 'gsg', name: 'German Sign Language' },
  { code: 'fsl', name: 'French Sign Language' },
  { code: 'kvk', name: 'Korean Sign Language' },
  { code: 'dse', name: 'Dutch Sign Language' },
  { code: 'epo', name: 'Esperanto' },
  { code: 'tok', name: 'Toki Pona' },
  { code: 'zxx', name: 'No language' },
]

/** The name of a VRChat language code, or null when the value is not one of VRChat's codes. */
export function calendarLanguageName(code: string): string | null {
  return CALENDAR_LANGUAGES.find((l) => l.code === code)?.name ?? null
}

/** The languages whose name or code starts with, or has a word starting with, what was typed. */
export function matchingCalendarLanguages(typed: string, picked: readonly string[]): { code: string; name: string }[] {
  const needle = typed.trim().toLowerCase()
  return CALENDAR_LANGUAGES.filter((l) => {
    if (picked.includes(l.code)) return false
    if (needle === '') return true
    return l.code.startsWith(needle) || l.name.toLowerCase().split(' ').some((word) => word.startsWith(needle))
  })
}
