`timescale 1ns/1ps
// Synchronous IEEE 1149.1 16-state JTAG TAP controller sampled on system clock.
// Supports 4-bit IR (1 = 32-bit IDCODE 32'h1357_9BDF, 2 = 16-bit scratch DR, F = 1-bit BYPASS).
module jtag_tap(
    input  wire clk,
    input  wire trst_n,
    input  wire tck,
    input  wire tms,
    input  wire tdi,
    output reg  tdo
);
    localparam [3:0]
        TLR = 4'd0, RTI = 4'd1,
        SEL_DR = 4'd2, CAP_DR = 4'd3, SHF_DR = 4'd4, EX1_DR = 4'd5, PAU_DR = 4'd6, EX2_DR = 4'd7, UPD_DR = 4'd8,
        SEL_IR = 4'd9, CAP_IR = 4'd10, SHF_IR = 4'd11, EX1_IR = 4'd12, PAU_IR = 4'd13, EX2_IR = 4'd14, UPD_IR = 4'd15;

    localparam [31:0] IDCODE_VAL = 32'h1357_9BDF;

    reg        prev_tck;
    reg [3:0]  tap_state;
    reg [3:0]  ir_reg;
    reg [3:0]  ir_shift;
    reg [31:0] dr_shift;
    reg [15:0] user_dr;

    always @(posedge clk) begin
        if (!trst_n) begin
            prev_tck  <= 1'b0;
            tap_state <= TLR;
            ir_reg    <= 4'h1;
            ir_shift  <= 4'h1;
            dr_shift  <= IDCODE_VAL;
            user_dr   <= 16'hCAFE;
            tdo       <= 1'b0;
        end else begin
            prev_tck <= tck;
            if (tck && !prev_tck) begin
                // Posedge TCK: TAP FSM transitions & Capture/Shift/Update
                case (tap_state)
                    TLR:    tap_state <= tms ? TLR : RTI;
                    RTI:    tap_state <= tms ? SEL_DR : RTI;
                    SEL_DR: tap_state <= tms ? SEL_IR : CAP_DR;
                    CAP_DR: tap_state <= tms ? EX1_DR : SHF_DR;
                    SHF_DR: tap_state <= tms ? EX1_DR : SHF_DR;
                    EX1_DR: tap_state <= tms ? UPD_DR : PAU_DR;
                    PAU_DR: tap_state <= tms ? EX2_DR : PAU_DR;
                    EX2_DR: tap_state <= tms ? UPD_DR : SHF_DR;
                    UPD_DR: tap_state <= tms ? SEL_DR : RTI;
                    SEL_IR: tap_state <= tms ? TLR : CAP_IR;
                    CAP_IR: tap_state <= tms ? EX1_IR : SHF_IR;
                    SHF_IR: tap_state <= tms ? EX1_IR : SHF_IR;
                    EX1_IR: tap_state <= tms ? UPD_IR : PAU_IR;
                    PAU_IR: tap_state <= tms ? EX2_IR : PAU_IR;
                    EX2_IR: tap_state <= tms ? UPD_IR : SHF_IR;
                    default: tap_state <= tms ? SEL_DR : RTI;
                endcase

                if (tap_state == TLR) begin
                    ir_reg <= 4'h1;
                end else if (tap_state == CAP_IR) begin
                    ir_shift <= 4'b0001;
                end else if (tap_state == SHF_IR) begin
                    ir_shift <= {tdi, ir_shift[3:1]};
                end else if (tap_state == UPD_IR) begin
                    ir_reg <= ir_shift;
                end else if (tap_state == CAP_DR) begin
                    if (ir_reg == 4'h1) dr_shift <= IDCODE_VAL;
                    else if (ir_reg == 4'h2) dr_shift <= {16'b0, user_dr};
                    else dr_shift <= 32'b0;
                end else if (tap_state == SHF_DR) begin
                    if (ir_reg == 4'h1) dr_shift <= {tdi, dr_shift[31:1]};
                    else if (ir_reg == 4'h2) dr_shift <= {16'b0, tdi, dr_shift[15:1]};
                    else dr_shift <= {31'b0, tdi};
                end else if (tap_state == UPD_DR) begin
                    if (ir_reg == 4'h2) user_dr <= dr_shift[15:0];
                end
            end else if (!tck && prev_tck) begin
                // Negedge TCK: drive TDO stably before next posedge sample
                if (tap_state == SHF_IR) tdo <= ir_shift[0];
                else if (tap_state == SHF_DR) tdo <= dr_shift[0];
                else tdo <= 1'b0;
            end
        end
    end
endmodule
