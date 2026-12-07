import { DOT, TONE, statusLineShort, type StatusRowId } from '@/lib/status'
import { useStatusRows } from '@/lib/useStatusRows'
import { cn } from '@/lib/utils'

/**
 * The one row at the foot of the sidebar: "All working", or the part that is not (a count when
 * several are), in the colour that part's row has.
 *
 * This is the one place an operator looks to find out that something is wrong, so a part that has
 * not answered reads "unknown" rather than green. Clicking it opens the Health page at the first
 * part that is not working, or at the top when all are.
 *
 * It replaced a row each for VRChat, Discord, Database and Sync, which said the same thing in four
 * lines. The Now page and the phone's menu say it with the same words (`statusLine`).
 */
export function StatusRows({ onOpen }: { onOpen: (section: StatusRowId | null) => void }) {
  // One poll shared with every other place that draws Modbot's status (lib/useStatusRows.ts).
  const line = statusLineShort(useStatusRows())

  return (
    <div className="mt-auto flex flex-col border-t border-t-(length:--hairline) pt-2">
      <button
        type="button"
        onClick={() => onOpen(line.section)}
        className="flex w-full items-center gap-2 px-4 py-1 text-left hover:bg-card/60"
        style={{ fontSize: 'var(--text-small)' }}
      >
        <span aria-hidden className={cn('size-1.5 shrink-0', DOT[line.tone])} />
        <span className={cn('truncate', line.tone === 'ok' ? 'text-muted-foreground' : TONE[line.tone])}>
          {line.text}
        </span>
      </button>
    </div>
  )
}
