import { useRef, useState } from 'react'
import { Popover } from 'radix-ui'
import { PopoverPortal } from '@/components/ui/dialog-portal'
import { calendarLanguageName, matchingCalendarLanguages } from '@/lib/calendarLanguages'

/**
 * An event's languages the way VRChat's website draws them: a chip for each, and a search box that
 * offers only VRChat's own list. Chips store the code and show the name. A saved value that is not a
 * code stays as a chip, marked, so it can be removed.
 */
export function LanguagePicker({ list, onChange }: { list: string[]; onChange?: (list: string[]) => void }) {
  const [typed, setTyped] = useState('')
  const [open, setOpen] = useState(false)
  const input = useRef<HTMLInputElement>(null)
  const matches = matchingCalendarLanguages(typed, list)

  const pick = (code: string) => {
    onChange?.([...list, code])
    setTyped('')
    input.current?.focus()
  }

  return (
    <div className="mt-1 flex flex-wrap gap-2">
      {list.map((code) => {
        const name = calendarLanguageName(code)
        return (
          <span
            key={code}
            className="inline-flex h-8 items-center gap-2 rounded-[2px] px-3 py-1"
            style={{ background: 'rgba(24,27,31,0.8)', boxShadow: `inset 0 0 0 1px ${name === null ? '#d9534f' : '#2d363f'}` }}
          >
            {name ?? code}
            {name === null && <span className="text-[12px] text-[#d9534f]">not on VRChat's list</span>}
            {onChange && (
              <button type="button" aria-label={`Remove ${name ?? code}`} onClick={() => onChange(list.filter((x) => x !== code))} className="opacity-60 hover:opacity-100">
                ✕
              </button>
            )}
          </span>
        )
      })}
      {onChange && (
        <Popover.Root open={open && matches.length > 0} onOpenChange={setOpen}>
          <Popover.Anchor asChild>
            <input
              ref={input}
              value={typed}
              onChange={(e) => {
                setTyped(e.target.value)
                setOpen(true)
              }}
              onFocus={() => setOpen(true)}
              onKeyDown={(e) => {
                if (e.key === 'Enter') {
                  e.preventDefault()
                  if (typed.trim() !== '' && matches.length > 0) pick(matches[0].code)
                }
              }}
              placeholder="Add a language"
              aria-label="Add a language"
              role="combobox"
              aria-expanded={open && matches.length > 0}
              className="h-8 w-40 rounded-[2px] bg-transparent px-3 outline-none placeholder:text-white/40"
              style={{ boxShadow: 'inset 0 0 0 1px #2d363f' }}
            />
          </Popover.Anchor>
          <PopoverPortal>
            <Popover.Content
              align="start"
              sideOffset={4}
              onOpenAutoFocus={(e) => e.preventDefault()}
              onInteractOutside={(e) => {
                if (e.target === input.current) e.preventDefault()
              }}
              className="z-50 flex max-h-[280px] w-[240px] flex-col overflow-y-auto rounded-md border border-[#2d363f] bg-[#181b1f] p-1 text-white shadow-lg"
            >
              {matches.map((l) => (
                <button
                  key={l.code}
                  type="button"
                  role="option"
                  aria-selected={false}
                  onMouseDown={(e) => e.preventDefault()}
                  onClick={() => pick(l.code)}
                  className="rounded px-3 py-1.5 text-left hover:bg-white/10"
                >
                  {l.name}
                </button>
              ))}
            </Popover.Content>
          </PopoverPortal>
        </Popover.Root>
      )}
    </div>
  )
}
