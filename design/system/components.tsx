import { useRef, type ButtonHTMLAttributes, type ImgHTMLAttributes, type InputHTMLAttributes } from 'react'
import { Icon, type IconName } from './Icon'

export function WaveButton({ loading = false, disabled, className = '', ...props }:
  Omit<ButtonHTMLAttributes<HTMLButtonElement>, 'children' | 'type'> & { loading?: boolean }) {
  return <button {...props} className={`mx-wave ${className}`} type="button"
    disabled={loading || disabled} aria-busy={loading}>
    {loading ? <span className="mx-spinner" aria-hidden="true" /> : <Icon name="play" />}
    {loading ? 'Собираем волну…' : 'Своя волна'}
  </button>
}

type ButtonProps = ButtonHTMLAttributes<HTMLButtonElement> & {
  variant?: 'primary' | 'secondary' | 'quiet'
}

export function Button({ className = '', type = 'button', variant = 'primary', ...props }: ButtonProps) {
  return <button {...props} className={`mx-button ${className}`} type={type} data-variant={variant} />
}

type IconButtonProps = Omit<ButtonProps, 'children' | 'aria-label' | 'variant'> & {
  icon: IconName
  label: string
  emphasized?: boolean
}

export function IconButton({ icon, label, emphasized = false, className = '', ...props }: IconButtonProps) {
  return <Button {...props} className={`mx-icon-button ${className}`} aria-label={label}
    variant={emphasized ? 'primary' : 'quiet'} data-emphasized={emphasized || undefined}>
    <Icon name={icon} />
  </Button>
}

type FilterChipProps = Omit<ButtonHTMLAttributes<HTMLButtonElement>, 'aria-pressed' | 'type'> & {
  pressed: boolean
}

export function FilterChip({ className = '', pressed, ...props }: FilterChipProps) {
  return <button {...props} type="button" className={`mx-chip ${className}`} aria-pressed={pressed} />
}

type SearchFieldProps = Omit<InputHTMLAttributes<HTMLInputElement>, 'aria-label' | 'type'> & {
  label: string
  onClear?: () => void
}

export function SearchField({ className = '', label, onClear, ...props }: SearchFieldProps) {
  const input = useRef<HTMLInputElement>(null)

  return <div className={`mx-search ${className}`} data-disabled={props.disabled || undefined}>
    <Icon name="search" size={16} />
    <input {...props} ref={input} type="search" aria-label={label} />
    {onClear && !!String(props.value ?? '') && <IconButton icon="close" label="Очистить поиск" disabled={props.disabled} onClick={() => {
      onClear()
      input.current?.focus()
    }} />}
  </div>
}

type ArtworkProps = ImgHTMLAttributes<HTMLImageElement> & {
  variant?: 'cover' | 'sleeve'
}

export function Artwork({ variant = 'cover', className = '', alt = '', ...props }: ArtworkProps) {
  return <span className={`mx-artwork ${className}`} data-variant={variant}>
    <img loading="lazy" decoding="async" {...props} alt={alt} />
  </span>
}
