import { useId } from 'react'
import { Icon } from './Icon'

export function Switch({ label, checked, onChange, disabled }: {
  label: string
  checked: boolean
  onChange: (checked: boolean) => void
  disabled?: boolean
}) {
  return <label className="mx-switch">
    {label}
    <input type="checkbox" role="switch" checked={checked} disabled={disabled}
      onChange={e => onChange(e.currentTarget.checked)} />
  </label>
}

type ChoiceProps<T extends string> = {
  label: string
  options: Readonly<Record<T, string>>
  value: T
  onChange: (value: T) => void
  disabled?: boolean
}

function Choices<T extends string>({ options, value, label, onChange, disabled, palette }: ChoiceProps<T> & { palette?: boolean }) {
  const group = useId()
  return <div className="mx-setting">
    <span id={group}>{label}</span>
    <div role="radiogroup" aria-labelledby={group} className={palette ? 'mx-palette' : 'mx-segments'}>
      {(Object.keys(options) as T[]).map(key =>
        <label key={key} data-color={palette ? key : undefined}>
          <input type="radio" name={group} value={key} checked={value === key}
            disabled={disabled} onChange={() => onChange(key)} aria-label={options[key]} />
          {palette ? <span>{value === key && <Icon name="check" size={16} />}</span> : options[key]}
        </label>)}
    </div>
  </div>
}

export function SegmentedControl<T extends string>(props: ChoiceProps<T>) {
  return <Choices {...props} />
}

const themes = { system: 'Системная', light: 'Светлая', dark: 'Тёмная' }
const materials = { auto: 'Авто', solid: 'Сплошной', glass: 'Стекло' }
const accents = { wave: 'Сиреневый', peach: 'Персиковый', pink: 'Розовый', mint: 'Мятный', blue: 'Голубой' }

export type AppearanceValue = {
  theme: keyof typeof themes
  material: keyof typeof materials
  accent: keyof typeof accents
}

export function Appearance({ value, onChange }: {
  value: AppearanceValue
  onChange: (next: AppearanceValue) => void
}) {
  return <div className="mx-appearance">
    <SegmentedControl label="Тема" options={themes} value={value.theme} onChange={theme => onChange({ ...value, theme })} />
    <SegmentedControl label="Материал" options={materials} value={value.material}
      onChange={material => onChange({ ...value, material })} />
    <Choices label="Акцент" options={accents} value={value.accent} palette onChange={accent => onChange({ ...value, accent })} />
  </div>
}
