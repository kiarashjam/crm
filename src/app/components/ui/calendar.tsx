"use client";

import * as React from "react";
import {
  ChevronDown,
  ChevronLeft,
  ChevronRight,
  ChevronUp,
} from "lucide-react";
import {
  DayButton,
  DayPicker,
  type ChevronProps,
  type DayButtonProps,
} from "react-day-picker";

import { cn } from "./utils";
import { buttonVariants } from "./button";

const chevrons = {
  left: ChevronLeft,
  right: ChevronRight,
  up: ChevronUp,
  down: ChevronDown,
};

function CalendarChevron({ className, style, orientation = "left" }: ChevronProps) {
  const Icon = chevrons[orientation];
  return <Icon className={cn("size-4", className)} style={style} aria-hidden />;
}

// Since v9, DayPicker puts the day's state classes (selected, today, outside...) on the
// grid cell. The look lives on the button inside it, as it did with v8: a selected day
// must stay dark when hovered, which the ghost button's own hover would otherwise cover.
// The library's DayButton is kept underneath because it moves the focus for the
// keyboard (arrow keys, Page Up and Down, Home and End).
function CalendarDayButton({ className, modifiers, ...props }: DayButtonProps) {
  return (
    <DayButton
      modifiers={modifiers}
      className={cn(
        className,
        modifiers.today && "bg-accent text-accent-foreground",
        modifiers.outside && "text-muted-foreground",
        modifiers.disabled && "text-muted-foreground opacity-50",
        modifiers.selected &&
          "bg-primary text-primary-foreground opacity-100 hover:bg-primary hover:text-primary-foreground focus:bg-primary focus:text-primary-foreground",
        modifiers.range_middle && "bg-accent text-accent-foreground",
      )}
      {...props}
    />
  );
}

function Calendar({
  className,
  classNames,
  components,
  showOutsideDays = true,
  ...props
}: React.ComponentProps<typeof DayPicker>) {
  const navButton = cn(
    buttonVariants({ variant: "outline" }),
    "size-7 bg-transparent p-0 opacity-50 hover:opacity-100 aria-disabled:pointer-events-none",
  );
  return (
    <DayPicker
      showOutsideDays={showOutsideDays}
      // The month and year with the two arrows just after them, as the calendar has
      // always looked: "around" puts the buttons inside the month, beside the caption,
      // and the month's grid lines them up, centred, above the days. The arrows stay
      // before the days in the tab order.
      navLayout="around"
      className={cn("p-3", className)}
      classNames={{
        months: "flex flex-col sm:flex-row gap-2",
        month: "grid grid-cols-[1fr_auto_auto_auto_1fr] items-center gap-y-4 pt-1",
        month_caption: "col-start-2 row-start-1 flex items-center",
        caption_label: "text-sm font-medium",
        button_previous: cn(navButton, "col-start-3 row-start-1 ml-1"),
        button_next: cn(navButton, "col-start-4 row-start-1 ml-1"),
        month_grid: "col-span-full row-start-2 w-full border-collapse space-x-1",
        weekdays: "flex",
        weekday:
          "text-muted-foreground rounded-md w-8 font-normal text-[0.8rem]",
        week: "flex w-full mt-2",
        day: cn(
          "relative p-0 text-center text-sm focus-within:relative focus-within:z-20 aria-selected:bg-accent",
          props.mode === "range"
            ? "first:aria-selected:rounded-l-md last:aria-selected:rounded-r-md"
            : "aria-selected:rounded-md",
        ),
        day_button: cn(
          buttonVariants({ variant: "ghost" }),
          "size-8 p-0 font-normal",
        ),
        range_start: "rounded-l-md",
        range_end: "rounded-r-md",
        hidden: "invisible",
        ...classNames,
      }}
      components={{
        Chevron: CalendarChevron,
        DayButton: CalendarDayButton,
        ...components,
      }}
      {...props}
    />
  );
}

export { Calendar };
