# Room to Move? How Postural Freedom Shapes XR Interaction Under Movement-Contingent Discomfort

[Short paper draft](ShortPaper.md) · [中文稿](Introduction.zh-CN.md) · [Protocol, measures and analysis](README.md)

*Short paper draft for a planned study. No participant results are reported.*

## Introduction

Extended reality (XR) lets people take a workspace from one room to another [1]. How much physical space do they need to use it? A designer might check that each control is within reach and that the hand can move it without hitting anything. Yet a control in front of the user may depend on empty space *behind* them.

Consider pulling open a virtual drawer. As the handle approaches, a user can bend their elbow further or shift their shoulder back. If bending the elbow feels uncomfortable, shifting the shoulder may let them open the drawer just as quickly and accurately. **The better users compensate, the easier it is for a performance test to miss the space they need to do so.**

If a user finishes just as quickly when movement feels uncomfortable, how can we tell whether the discomfort had little effect or the user found a way around it? Research on situationally induced impairments and disabilities (SIIDs) distinguishes a limit on bodily function from difficulty completing a task [2]. Prior work has quantified the effects of walking and carrying objects on XR input [3] and of load placement on shoulder fatigue [4]. People can also adjust how they coordinate the arm and shoulder to avoid discomfort [5]. What remains unclear is how much task performance depends on having room for that adjustment.

We vary the space behind the user while keeping the hand’s path clear. Participants push and pull a ring along a straight virtual wire [6, 7], either free to reposition or with their back against a wall. We use eTactileKit [8] to vary electrotactile feedback with elbow flexion. This lets users change the feedback they receive by adjusting their posture while keeping the ring on the same path. We compare ordinary tactile feedback with feedback calibrated to elicit discomfort and include a baseline without stimulation.

We test two linked predictions. First, when users can reposition freely, we expect them to shift their shoulder farther back and bend their elbow less under discomfort-targeted feedback than under ordinary tactile feedback. We compare these movements on the half of the wire closest to the body. Second, we expect the additional movement time under discomfort-targeted feedback to be greater at the wall. We also check accuracy and completion rates. Reversing direction puts the same near-body segment first on a push and last on a pull, helping distinguish adjustments near the body from those at movement onset.

A general slowdown at the wall would leave our question open. If both predictions hold, an open-room evaluation could underestimate the time cost of discomfort-targeted feedback in a confined setting. For a control operated in front of the body, that would give designers a reason to report how much space users had behind them.

## References

1. Büschel, Biener, and Schmalstieg. [Spatial Context Switches During Knowledge Tasks in Extended Reality](https://doi.org/10.1145/3772318.3791416). CHI 2026.
2. Li et al. [A Survey on Situational Impairments Research in Mixed Reality](https://tinghui-li.com/assets/pdf/arxiv26-survey.pdf#page=3). 2026 preprint, §2.1.1.
3. Li et al. [Estimating the Effects of Encumbrance and Walking on Mixed Reality Interaction](https://doi.org/10.1145/3706598.3713492). CHI 2025.
4. Li et al. [Weight-Induced Consumed Endurance (WICE)](https://doi.org/10.1145/3746059.3747745). UIST 2025.
5. Kühn et al. [Arm movement adaptation to concurrent pain constraints](https://doi.org/10.1038/s41598-021-86173-7). Scientific Reports 2021.
6. Amini et al. [Tunnels vs. Wires](https://mrezaamini.github.io/papers/vrst25-tunnels.pdf#page=5). VRST 2025, Fig. 2c and §4.
7. Amini et al. [Improving the Steering Law Throughput Calculation by Defining Effective Parameters for 3D Virtual Environments](https://mrezaamini.github.io/papers/chi26-steeringTP.pdf#page=5). CHI 2026, §§4.3–4.4.
8. Perera et al. [eTactileKit](https://doi.org/10.1145/3746059.3747796). UIST 2025.
