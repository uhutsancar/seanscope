import { useId, useRef, useState, type KeyboardEvent, type ReactNode, type ToggleEvent } from 'react';
import { cx } from './cx';
import { Icon, type IconName } from './Icon';
import styles from './Menu.module.css';

export interface MenuItem {
  label: string;
  icon?: IconName;
  hint?: string;
  disabled?: boolean;
  onSelect: () => void;
}

interface MenuProps {
  label: string;
  items: MenuItem[];
  children: ReactNode;
  triggerClassName?: string | undefined;
  align?: 'start' | 'end';
}

const GAP_PX = 4;
const EDGE_PX = 8;

// Built on the popover API: top layer (never clipped by a panel), light dismiss, Escape and focus return.
export function Menu({ label, items, children, triggerClassName, align = 'start' }: MenuProps) {
  const id = useId();
  const [open, setOpen] = useState(false);
  const trigger = useRef<HTMLButtonElement>(null);
  const popover = useRef<HTMLDivElement>(null);

  const onToggle = (event: ToggleEvent<HTMLDivElement>) => {
    const isOpen = event.newState === 'open';
    setOpen(isOpen);
    if (isOpen && trigger.current && popover.current) {
      place(trigger.current, popover.current, align);
      popover.current.querySelector<HTMLButtonElement>('[role="menuitem"]:not(:disabled)')?.focus();
    }
  };

  return (
    <>
      <button
        ref={trigger}
        type="button"
        className={cx(styles.trigger, triggerClassName)}
        popoverTarget={id}
        aria-haspopup="menu"
        aria-expanded={open}
        aria-label={label}
        title={label}
      >
        {children}
      </button>
      <div
        ref={popover}
        id={id}
        popover="auto"
        role="menu"
        aria-label={label}
        className={styles.menu}
        onToggle={onToggle}
        onKeyDown={moveFocus}
      >
        {items.map((item) => (
          <button
            key={item.label}
            type="button"
            role="menuitem"
            className={styles.item}
            disabled={item.disabled}
            onClick={() => {
              popover.current?.hidePopover();
              trigger.current?.focus();
              item.onSelect();
            }}
          >
            {item.icon && <Icon name={item.icon} />}
            <span className={styles.label}>{item.label}</span>
            {item.hint && <span className={styles.hint}>{item.hint}</span>}
          </button>
        ))}
      </div>
    </>
  );
}

function place(trigger: HTMLElement, popover: HTMLElement, align: 'start' | 'end') {
  const view = trigger.ownerDocument.defaultView ?? window;
  const anchor = trigger.getBoundingClientRect();
  const width = popover.offsetWidth;
  const preferred = align === 'end' ? anchor.right - width : anchor.left;
  popover.style.left = `${String(Math.max(EDGE_PX, Math.min(preferred, view.innerWidth - width - EDGE_PX)))}px`;
  popover.style.top = `${String(anchor.bottom + GAP_PX)}px`;
}

function moveFocus(event: KeyboardEvent<HTMLDivElement>) {
  const items = [
    ...event.currentTarget.querySelectorAll<HTMLButtonElement>('[role="menuitem"]:not(:disabled)'),
  ];
  const index = items.indexOf(event.target as HTMLButtonElement);
  const next = { ArrowDown: index + 1, ArrowUp: index - 1, Home: 0, End: items.length - 1 }[event.key];
  if (next === undefined || items.length === 0) return;
  event.preventDefault();
  items[(next + items.length) % items.length]?.focus();
}
