import { fireEvent, render, screen } from "@testing-library/react"
import { describe, expect, it, vi } from "vitest"

import { EnvironmentCombobox } from "./EnvironmentCombobox"

const options = ["dev", "staging", "production"]

describe("EnvironmentCombobox", () => {
  it("suggests every known name and fills the field when one is picked", () => {
    const onChange = vi.fn()
    render(<EnvironmentCombobox id="env" value="" onChange={onChange} options={options} />)

    fireEvent.click(screen.getByLabelText("Environment suggestions"))
    expect(screen.getAllByRole("option")).toHaveLength(3)
    fireEvent.click(screen.getByRole("option", { name: "staging" }))

    expect(onChange).toHaveBeenCalledWith("staging")
  })

  it("does not open the list while typing, and keeps a name that is not in the list", () => {
    const onChange = vi.fn()
    render(<EnvironmentCombobox id="env" value="" onChange={onChange} options={options} />)

    fireEvent.change(screen.getByLabelText("Environment name"), { target: { value: "custom-env" } })
    expect(onChange).toHaveBeenCalledWith("custom-env")
    expect(screen.queryByRole("listbox")).toBeNull()
    expect(screen.queryAllByRole("option")).toHaveLength(0)
  })

  it("shows every known name from the chevron even with a typed value", () => {
    render(<EnvironmentCombobox id="env" value="sta" onChange={() => {}} options={options} />)

    fireEvent.click(screen.getByLabelText("Environment suggestions"))
    expect(screen.getAllByRole("option").map((option) => option.textContent)).toEqual(options)
  })

  it("submits on Enter and closes on Escape", () => {
    const onEnter = vi.fn()
    render(<EnvironmentCombobox id="env" value="dev" onChange={() => {}} options={options} onEnter={onEnter} />)
    const input = screen.getByLabelText("Environment name")

    fireEvent.keyDown(input, { key: "Enter" })
    expect(onEnter).toHaveBeenCalledTimes(1)

    fireEvent.change(input, { target: { value: "dev" } })
    fireEvent.keyDown(input, { key: "Escape" })
    expect(screen.queryByRole("listbox")).toBeNull()
  })
})
