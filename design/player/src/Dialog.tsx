import { useLayoutEffect, useRef, type ReactNode } from 'react'
import { Icon } from './Icon'

type Props = { title: string; onClose: () => void; children: ReactNode; className?: string }

export function Modal({ title, onClose, children, className }: Props) {
  const ref = useRef<HTMLDialogElement>(null)
  useLayoutEffect(() => {
    const dialog = ref.current!
    dialog.showModal()
    return () => dialog.close()
  }, [])
  return <dialog ref={ref} className={className} aria-label={title}
    onCancel={event => { event.preventDefault(); onClose() }}
    onClick={event => { if (event.target === event.currentTarget) onClose() }}>
    {children}
  </dialog>
}

export function Dialog({ title, onClose, children, className = '' }: Props) {
  return <Modal title={title} onClose={onClose} className={'dialog ' + className}>
    <div className="dialog-body">
      <div className="section-heading"><h2>{title}</h2><button className="icon-button" onClick={onClose} aria-label="Закрыть"><Icon name="close" /></button></div>
      {children}
    </div>
  </Modal>
}
