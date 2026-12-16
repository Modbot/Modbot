import { useState } from 'react'
import { Button } from '@/components/ui/button'
import { Empty } from '@/components/ListParts'
import type { RowState } from '@/components/PanelGrid'
import { Input } from '@/components/ui/input'
import { Textarea } from '@/components/ui/textarea'
import { cn } from '@/lib/utils'

/** The small furniture every settings card is built from. */

export { Checkbox } from '@/components/ui/checkbox'
export { Fact, Row } from '@/components/ui/fact-row'

/** A labelled one-line field. `mono` is for a value that is an id, an address or a key. */
export function Field({
  label,
  value,
  placeholder,
  maxLength,
  mono,
  disabled,
  onChange,
}: {
  label: string
  value: string
  placeholder?: string
  maxLength?: number
  mono?: boolean
  disabled?: boolean
  onChange: (v: string) => void
}) {
  return (
    <label className="flex flex-col gap-1" style={{ fontSize: 'var(--text-small)' }}>
      <span className="text-muted-foreground">{label}</span>
      <Input
        className={cn(mono && 'font-mono')}
        placeholder={placeholder}
        maxLength={maxLength}
        disabled={disabled}
        value={value}
        onChange={(e) => onChange(e.target.value)}
      />
    </label>
  )
}

/** A field for a whole number. The value stays a string so an empty box stays empty. */
export function NumberField({
  label,
  value,
  min,
  max,
  onChange,
}: {
  label: string
  value: string
  min?: number
  max?: number
  onChange: (v: string) => void
}) {
  return (
    <label className="flex flex-col gap-1" style={{ fontSize: 'var(--text-small)' }}>
      <span className="text-muted-foreground">{label}</span>
      <Input
        type="number"
        inputMode="numeric"
        min={min}
        max={max}
        value={value}
        onChange={(e) => onChange(e.target.value)}
      />
    </label>
  )
}

/** A field for something longer than one line -- a message, a note. */
export function LongField({
  label,
  value,
  placeholder,
  rows = 3,
  maxLength,
  onChange,
}: {
  label: string
  value: string
  placeholder: string
  rows?: number
  maxLength?: number
  onChange: (v: string) => void
}) {
  return (
    <label className="flex flex-col gap-1" style={{ fontSize: 'var(--text-small)' }}>
      <span className="text-muted-foreground">{label}</span>
      <Textarea
        rows={rows}
        maxLength={maxLength}
        placeholder={placeholder}
        value={value}
        onChange={(e) => onChange(e.target.value)}
      />
    </label>
  )
}

/** A field whose value is hidden as it is typed. `mono` as on `Field`. */
export function PasswordField({
  label,
  value,
  mono,
  placeholder,
  onChange,
}: {
  label: string
  value: string
  mono?: boolean
  placeholder?: string
  onChange: (v: string) => void
}) {
  return (
    <label className="flex flex-col gap-1" style={{ fontSize: 'var(--text-small)' }}>
      <span className="text-muted-foreground">{label}</span>
      <Input
        type="password"
        placeholder={placeholder}
        className={cn(mono && 'font-mono')}
        autoComplete="new-password"
        value={value}
        onChange={(e) => onChange(e.target.value)}
      />
    </label>
  )
}

/**
 * An on/off switch with its label beside it. The track is two thirds of the control height and
 * the row is a control high, so the switch grows with the density the way a button does, and at
 * VR the row is the 48px target.
 */
export function Switch({
  checked,
  disabled,
  onChange,
  children,
}: {
  checked: boolean
  disabled?: boolean
  onChange: (checked: boolean) => void
  children: React.ReactNode
}) {
  return (
    <label
      className={cn('flex min-h-(--control-h) w-fit items-center gap-3', disabled ? 'opacity-50' : 'cursor-pointer')}
      style={{ fontSize: 'var(--text-small)' }}
    >
      <button
        type="button"
        role="switch"
        aria-checked={checked}
        disabled={disabled}
        onClick={() => onChange(!checked)}
        className={cn(
          'relative inline-flex h-(--switch-h) w-[calc(var(--switch-h)*1.8)] shrink-0 items-center rounded-sm transition-colors',
          'focus-visible:outline-2 focus-visible:outline-offset-1 focus-visible:outline-ring',
          checked ? 'bg-primary' : 'bg-input',
        )}
        style={{ '--switch-h': 'calc(var(--control-h) * 2 / 3)' } as React.CSSProperties}
      >
        <span
          className={cn(
            'inline-block size-[calc(var(--switch-h)-4px)] rounded-xs bg-background transition-transform',
            checked ? 'translate-x-[calc(var(--switch-h)*0.8+2px)]' : 'translate-x-[2px]',
          )}
        />
      </button>
      <span className="font-medium">{children}</span>
    </label>
  )
}

/** Muted text at the small size. */
export function Hint({ className, children }: { className?: string; children: React.ReactNode }) {
  return (
    <p className={cn('text-muted-foreground', className)} style={{ fontSize: 'var(--text-small)' }}>
      {children}
    </p>
  )
}

/** The outcome of a save or a check, beside the button that caused it. */
export function Outcome({
  tone,
  children,
}: {
  tone: 'ok' | 'problem'
  children: React.ReactNode
}) {
  if (!children) return null

  return (
    <span
      className={tone === 'ok' ? 'text-ok' : 'text-destructive'}
      style={{ fontSize: 'var(--text-small)' }}
    >
      {children}
    </span>
  )
}

/**
 * A section's loading state and load failures, filling the row a section's cards would have taken:
 * the list pages' `Empty`, the width of the grid. A failure passes `tone="danger"` and the read to
 * run again as `onTryAgain`, so pressing it never redraws the other sections and what is typed in
 * them.
 */
export function Placeholder(row: RowState) {
  return <Empty className="col-span-12" {...row} />
}

/**
 * An action that takes something away, on a row or in a footer (console look §12.1.1): the first
 * press swaps it in place for a `destructive` button and a `ghost` Cancel, and only the second
 * press acts. `confirm` is the red button's word when it should say more than the first one.
 */
export function ConfirmButton({
  children,
  confirm,
  onConfirm,
  disabled,
  size = 'xs',
  variant = 'ghost',
  type = 'button',
  title,
}: {
  children: React.ReactNode
  confirm?: React.ReactNode
  onConfirm: () => void
  disabled?: boolean
  size?: 'xs' | 'sm'
  variant?: 'ghost' | 'outline' | 'default' | 'destructive'
  type?: 'button'
  /** Why the button cannot be pressed, when it cannot. */
  title?: string
}) {
  const [asking, setAsking] = useState(false)

  if (asking)
    return (
      <span className="inline-flex flex-wrap items-center gap-2">
        <Button
          type={type}
          size={size}
          variant="destructive"
          disabled={disabled}
          onClick={() => {
            setAsking(false)
            onConfirm()
          }}
        >
          {confirm ?? children}
        </Button>
        <Button type="button" size={size} variant="ghost" onClick={() => setAsking(false)}>
          Cancel
        </Button>
      </span>
    )

  return (
    <Button type={type} size={size} variant={variant} disabled={disabled} title={title} onClick={() => setAsking(true)}>
      {children}
    </Button>
  )
}
