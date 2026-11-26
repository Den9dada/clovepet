# ClovePet

A lightweight, autonomous desktop companion that physically inhabits the user's desktop environment, interacts with real windows and files through permission-gated skills, and supports pluggable decision brains and visual forms.

## Language

### Core Entities

**Pet**:
The autonomous desktop companion entity that lives on the user's desktop, maintains its own internal state, and acts through a body, a brain, and a visual avatar.
_Avoid_: Agent, character, widget, bot

**Avatar**:
The visual representation of the Pet (such as pixel-art sprites, 2D skeletal animation, Live2D, or a 3D model), driven purely by semantic pose and expression intents.
_Avoid_: Skin, sprite, model, renderer

**Brain**:
The decision-making source that chooses what the Pet wants to do next—ranging from a local routine scheduler to a large language model.
_Avoid_: AI, controller, script

### Activities

**Locomotion**:
A physical movement mode by which the Pet traverses the desktop and window edges (such as walking, running, jumping, wall-climbing, hanging, pouncing, gliding, or being picked up).
_Avoid_: Action, skill, movement skill

**Skill**:
A permission-gated capability that causes real side effects on the user's operating system or data (such as deleting, copying, moving files, or dragging, resizing, and arranging windows), always paired with an expressive animation.
_Avoid_: Command, feature, tool, behavior

**Behavior**:
An autonomous daily or idle activity that changes only the Pet's own internal state and visual performance (such as sleeping, eating, idling, or wandering) without modifying user files or windows.
_Avoid_: Skill, action, task

### Governance

**Autonomy Mode**:
The user-selected policy governing how freely the Pet may move and interact with the desktop without interrupting the user's focus.
_Avoid_: Permission level, AI mode, difficulty

### Perception & State

**Desktop Snapshot**:
The cached, filtered view of visible desktop windows, work areas, and monitor bounds that the Pet perceives and physically interacts with.
_Avoid_: Window list, screen state, environment cache

**Vitality State**:
The Pet's three lightweight internal dimensions—Energy, Hunger, and Mood—that gently bias autonomous Behaviors without punitive failure states.
_Avoid_: Health, stats, needs bar

**Skill Trigger**:
An entry point that invokes a Skill with target context, such as a system context menu action, a drag-and-drop onto the Pet, a quick menu, or a Brain request.
_Avoid_: Command source, shortcut, hook

**Anchor**:
The canonical bottom-center reference point shared across all Avatar poses and frames so visual transitions occur without position jitter.
_Avoid_: Pivot, origin, offset
