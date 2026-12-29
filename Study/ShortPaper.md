# Room to Move? How Postural Freedom Shapes XR Interaction Under Movement-Contingent Discomfort

**Study draft for a short paper** · [Introduction and references](Introduction.md) · [中文引言](Introduction.zh-CN.md) · [Protocol](README.md)

## Working abstract

An XR control may be within reach in two rooms even if only one gives users enough space to adjust their posture. This makes stable task performance difficult to interpret. A user who experiences discomfort may maintain speed and accuracy by changing how they move. We investigate when that freedom matters for a control in front of the body. Participants will push and pull a virtual ring along a wire, standing freely or with their back against a wall. We will compare ordinary tactile feedback with feedback calibrated to elicit discomfort, both linked to elbow flexion. We will test whether the movement-time difference between these conditions increases at the wall and examine posture at matched positions on the wire. The study addresses what an open-room evaluation can tell designers about using the same control in a more confined setting.

## Introduction

[Read the introduction and numbered references](Introduction.md#introduction) · [中文引言](Introduction.zh-CN.md)

## Study design

**Task.** We adapt the translational ring-and-wire task used in prior 3D steering research [6, 7]. The controller moves the centre of a virtual ring along a straight, horizontal wire. The ring remains perpendicular to the wire. A 5 cm inner diameter and a 1 cm wire diameter permit 2 cm of radial movement from the centreline before contact. Participants are instructed to move quickly and accurately. Contact changes the ring's colour without stopping or correcting the motion.

**Stances and feedback.** We will use a within-participant design. In Free, participants can adjust their posture and step. In Wall, they maintain back contact with a wall. We will position the 25 cm wire relative to each participant's shoulder and reach at the start of each stance and keep it fixed in world coordinates for that stance. Participants will experience a no-output baseline (B), ordinary tactile feedback (T) and feedback calibrated to elicit discomfort (D). T and D use the same elbow-angle mapping with individually calibrated endpoints. The study uses the existing eTactileKit platform [8].

**Procedure.** Each stance begins with four practice movements. The three feedback blocks each contain six pushes and six pulls in shuffled order, yielding 72 formal trials per participant. We cross two stance orders with six feedback orders and repeat the assigned feedback order in both stances. Participants will rate current arm fatigue before practice and after each block. Block ratings also cover sensation intensity, unpleasantness, peak pain and movement-related worry. These ratings describe the block as a whole.

**Measurements.** The movement window begins at the first valid entry and ends at the first forward exit. We will interpolate each crossing between successive frames. We will include all formal trials in completion rates and analyse movement time and precision on completed trials, including off-centre exits. We will report timeouts, interrupted attempts and tracking coverage. Each participant contributes one contrast per outcome. Repetitions and frames provide within-participant observations.

## Planned analysis

The primary outcome is movement time. For each stance and direction, we will subtract the mean time in T from that in D. We will subtract the Free difference from the Wall difference, then weight push and pull equally. A positive estimate indicates a larger D versus T time cost at the wall. We will report participant-level differences and uncertainty, and inspect completion, time outside the radial tolerance and contact-free completions without retreat for speed–accuracy trade-offs.

For movement strategy, we will compare near-half elbow flexion and shoulder displacement in Free, using head displacement as complementary evidence. We will inspect the same measures in Wall. The near 12.5 cm occurs at opposite ends of pushes and pulls. We will examine this spatial pattern alongside first command position and pre-entry movement. Differences in command timing, perceived intensity or salience limit attribution to unpleasantness alone. Back contact may also provide support. Neither an estimated shoulder shift nor a head displacement uniquely identifies a step.

## Figures to prepare from measured data

1. **The control and its surroundings.** Draw two side views with identical hand paths. Keep the space in front clear in both and add the wall behind the user in one. Label any proposed shoulder shift as a hypothesis. Mark the near half at the start of a push and the end of a pull.
2. **Interaction cost.** Pair each participant's D minus T time difference in Free and Wall. Show completion and radial error alongside time. Keep the no-output baseline visible.
3. **Movement strategy.** Align pushes and pulls by distance from the near end. Show elbow flexion and shoulder displacement, with tracking coverage and the locations of first nonzero commands.

## Decisions before data collection

Use pilot measurements to check reach, visibility, tracking stability, the contrast between feedback conditions and the feasibility of the timing window. Specify the target sample size based on precision or power for the within-person contrast. Define tracking exclusions, handling of incomplete pairs and the smallest meaningful time difference before the main study. A claim of preserved performance requires evidence of equivalence within a justified margin. Document ethics review, consent and apparatus checks in the final methods. Results and design recommendations await measured data.
