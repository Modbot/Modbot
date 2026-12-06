import { Badge } from '@/components/ui/badge'
import { dateTime } from '@/components/charts'
import type { EarlierMessageText } from '@/lib/api'

/** The "Edited" mark for a message whose earlier texts are known; nothing when it was never edited. */
export function EditedMark({ earlier }: { earlier: EarlierMessageText[] }) {
  if (earlier.length === 0) return null
  return <Badge variant="outline">Edited</Badge>
}

/** The texts a message had before each edit, oldest first, each with the time it was replaced on hover. */
export function EarlierTexts({ earlier }: { earlier: EarlierMessageText[] }) {
  if (earlier.length === 0) return null
  return (
    <ul className="mt-1 flex flex-col gap-0.5 border-l-2 pl-2 text-muted-foreground">
      {earlier.map((e, i) => (
        <li key={`${e.replacedAt}:${i}`} title={dateTime(e.replacedAt)} className="break-words whitespace-pre-wrap">
          {e.text || 'No text'}
        </li>
      ))}
    </ul>
  )
}
